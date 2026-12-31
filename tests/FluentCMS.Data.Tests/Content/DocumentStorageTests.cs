using FluentCMS.Data.Tests.Query;

namespace FluentCMS.Data.Tests.Content;

// The content tests, run again for types that keep their entries as documents in the shared tables.
[DocumentStorage]
public sealed class DocumentContentServiceWriteTests : ContentServiceWriteTests;

[DocumentStorage]
public sealed class DocumentContentServiceReadTests : ContentServiceReadTests;

[DocumentStorage]
public sealed class DocumentContentServiceCarryTests : ContentServiceCarryTests;

[DocumentStorage]
public sealed class DocumentContentServiceRelationKeepTests : ContentServiceRelationKeepTests;

[DocumentStorage]
public sealed class DocumentPublishingTransitionTests : PublishingTransitionTests;

[DocumentStorage]
public sealed class DocumentSharedFieldTests : SharedFieldTests;

[DocumentStorage]
public sealed class DocumentVersionDiffTests : VersionDiffTests;

[DocumentStorage]
public sealed class DocumentTrashTests : TrashTests;

[DocumentStorage]
public sealed class DocumentTrashPurgeJobTests : TrashPurgeJobTests;

[DocumentStorage]
public sealed class DocumentBlockIdTests : BlockIdTests;

[DocumentStorage]
public sealed class DocumentReferenceIntegrityTests : ReferenceIntegrityTests;

[DocumentStorage]
public sealed class DocumentNestedTargetTests : NestedTargetTests;

[DocumentStorage]
public sealed class DocumentAutosaveTests : AutosaveTests;

[DocumentStorage]
public sealed class DocumentTransferTests : TransferTests;

[DocumentStorage]
public sealed class DocumentFilterTests : FilterTests;

[DocumentStorage]
public sealed class DocumentPaginationTests : PaginationTests;

[DocumentStorage]
public sealed class DocumentPopulationTests : PopulationTests;

[DocumentStorage]
public sealed class DocumentBadInputTests : BadInputTests;

[DocumentStorage]
public sealed class DocumentCompiledSqlTests : CompiledSqlTests;

[DocumentStorage]
public sealed class DocumentReverseRelationQueryTests : ReverseRelationQueryTests;

[DocumentStorage]
public sealed class DocumentSearchQueryTests : SearchQueryTests;

// The query tests once more with every field indexed.
[DocumentStorage(Indexed = true)]
public sealed class IndexedFilterTests : FilterTests;

[DocumentStorage(Indexed = true)]
public sealed class IndexedPaginationTests : PaginationTests;

[DocumentStorage(Indexed = true)]
public sealed class IndexedPopulationTests : PopulationTests;

[DocumentStorage(Indexed = true)]
public sealed class IndexedContentServiceReadTests : ContentServiceReadTests;

[DocumentStorage(Indexed = true)]
public sealed class IndexedContentServiceWriteTests : ContentServiceWriteTests;

[DocumentStorage(Indexed = true)]
public sealed class IndexedPublishingTransitionTests : PublishingTransitionTests;

[DocumentStorage(Indexed = true)]
public sealed class IndexedTrashTests : TrashTests;
