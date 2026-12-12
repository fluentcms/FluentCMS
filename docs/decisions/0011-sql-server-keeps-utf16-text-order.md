# 0011 Keep SQL Server's content text as nvarchar under a binary collation

## Status

Accepted. It settles [#3581](https://github.com/fluentcms/FluentCMS/issues/3581) against the change it proposed. "Text order across providers, as built" in section 4.3 of the [backend technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/backend-technical-spec.md) stays as it is.

## Date

2026-12-12

## Context

SQL Server stores the text columns of content fields as `nvarchar(n)` or `nvarchar(max)` under `Latin1_General_100_BIN2`, which compares UTF-16 units. A character at U+10000 or above is a surrogate pair whose first unit is in D800 to DBFF. On SQL Server it therefore sorts before a character in U+E000 to U+FFFF. On SQLite and PostgreSQL it sorts after one, because they compare UTF-8 bytes, which is code point order. `PaginationTests.TextAboveUFFFFSortsByCodePointExceptByUtf16UnitOnSqlServer` pins this difference.

[#3581](https://github.com/fluentcms/FluentCMS/issues/3581) proposed storing that text as `varchar(n)` or `varchar(max)` under `Latin1_General_100_BIN2_UTF8`, which needs SQL Server 2019, the minimum supported version, and checking first on a server whether that gives code point order. Nobody ran FluentCMS on SQL Server yet, so a migration path for existing tables was not needed.

### What was measured

Measured on 12 December 2026 on SQL Server 2019 (15.0.4500.2, CU32 GDR) and 2025 (17.0.5035.5, CU10), on a database with the server's default collation `SQL_Latin1_General_CP1_CI_AS`. Both versions gave the same results. The probe table was `t (id int IDENTITY PRIMARY KEY, v varchar(800) COLLATE Latin1_General_100_BIN2_UTF8 NOT NULL)` with an index on `v`. The plans were read with `SET STATISTICS XML ON` over 50,001 rows.

- **Order holds.** `ORDER BY v` over fourteen strings returns code point order: U+D7FF, U+E000, U+FF21, U+FFFD, U+10000 and U+1F600 in that order, and `z` followed by U+FF21 before `z` followed by U+1F600. The strings of the pagination test come back in the order SQLite and PostgreSQL give, and a descending sort is the exact reverse.
- **A `varchar` parameter loses characters.** This is the parameter EF Core sends for a `varchar(n)` property. SqlClient encodes it in the code page of the database's default collation, here 1252, before it reaches the column. A text of Cyrillic, CJK and Arabic letters, an emoji and a private-use character was stored as `?` except for its Latin-1 letters, and an equality filter with a `varchar` parameter found nothing.
- **A plain `nvarchar` parameter keeps the data but breaks the order and the index.** EF Core sends one for `HasColumnType("varchar(n)").IsUnicode(true)`. The insert round-trips byte for byte, and the stored bytes are the UTF-8 of the text. But `nvarchar` takes precedence over `varchar`, so a comparison converts the column to `nvarchar` and compares UTF-16 units again: `v > N'Ａ'` (U+FF21) returned nothing, where code point order puts U+1F600 after it, so a cursor would skip rows. An equality filter `v = @p` read the whole index (50,001 rows) through `CONVERT_IMPLICIT(nvarchar, v)`.
- **An explicit cast is correct and seeks.** With `v = CAST(@p COLLATE Latin1_General_100_BIN2_UTF8 AS varchar(max))` and an `nvarchar` parameter, equality read 1 row. The keyset range `v > …` read 10 rows for a `TOP (10)`, ascending and descending, and the range found U+1F600 after U+FF21. A `LIKE` prefix seeked too, and the plan had no implicit conversion of the column. Casting to `varchar(n)` instead of `varchar(max)` gives a plain seek, but it cuts a longer value and can then match a different row.

### Sizes

Validation counts `string.Length`, which is UTF-16 units. One unit takes at most 3 UTF-8 bytes, and a surrogate pair takes 4 bytes for its 2 units, so `varchar(3 × maxLength)` holds every valid value:

| Field | Length | Column | Index key, worst case |
| --- | --- | --- | --- |
| `select` | 64 | `varchar(192)` | fits 1700 bytes |
| `slug` | 200 | `varchar(600)` | fits 1700 bytes |
| `email` | 254 | `varchar(762)` | fits 1700 bytes |
| `url` | 2048 | `varchar(6144)` | over 1700 bytes, warned, as `nvarchar(2048)` is today |
| text with `maxLength` m | m | `varchar(3m)` up to m = 2666, else `varchar(max)` | `varchar(max)` cannot be a key |

Today an `[Indexed]` or `[Unique]` text field may declare up to 4000 characters, which is `nvarchar(m)`, created with SQL Server's warning about the 1700-byte key. With UTF-8 a declared length from 2667 to 4000 would need `varchar(max)`, and `CREATE INDEX` refuses it with error 1919, so such a field could no longer be created on SQL Server.

## Decision

SQL Server keeps content text as `nvarchar` under `Latin1_General_100_BIN2`. The difference around U+FFFF stays as section 4.3 of the specification describes it, and so does the pagination test that pins it.

The UTF-8 column gives the right order only when every query parameter and constant compared with a content text column is cast as above. EF Core has no public hook for that, so it would take a custom SQL Server `QuerySqlGenerator` on EF's internal API (`EF1001`). A path the cast misses, such as a new translation or a parameter whose type mapping is inferred elsewhere, would give a wrong cursor page or a full index read, and nothing would report an error. Together with the loss of the indexed lengths from 2667 to 4000, that risk is larger than the difference it removes: it touches only texts whose first differing character is at U+10000 or above against one in U+E000 to U+FFFF.

## Not taken

- **`varchar` under `Latin1_General_100_BIN2_UTF8` with `varchar` parameters.** These lose characters on any database whose default collation is not UTF-8.
- **The same columns with plain `nvarchar` parameters.** Range filters compare UTF-16 units, so the order is the same as today, and equality reads the whole index.
- **The same columns with a cast in a custom query generator.** It is correct, but it rests on EF's internal API, and it fails silently, as described above.
- **Requiring a database whose default collation is UTF-8.** SqlClient would then encode `varchar` parameters in UTF-8. But a host does not always choose the collation of its database, and nothing would stop a host from running on one that is not UTF-8.

## Consequences

- No change to code, the model or migrations. A client that sorts or merges pages itself still compares by UTF-16 unit on SQL Server and by code point elsewhere, as section 4.3 says.
- This would be reopened by a public EF Core hook that casts the parameters of a column, or by a report from a real site that the order around U+FFFF matters to it.
