// The system fields of an entry, which the server sets; a write leaves them out.
export interface Entry {
  id: string;
  status?: string;
  locale?: string;
  version?: number;
  createdAt?: string;
  createdBy?: string;
  updatedAt?: string;
  updatedBy?: string;
  publishedAt?: string | null;
  // The pending schedules of the locale, which only the Management API answers.
  scheduledPublishAt?: string | null;
  scheduledUnpublishAt?: string | null;
}

// Whether a draft may be published now, and when open is false why not: the code and the message of the gate that is closed,
// and whether the caller may publish past it with bypassGate.
export interface PublishGate {
  open: boolean;
  code?: string | null;
  message?: string | null;
  canBypass: boolean;
}

// The last schedule of the locale, when it was refused at its time: what was scheduled, when it was refused, and the codes of
// the refusal, which name no field.
export interface RefusedSchedule {
  action: "publish" | "unpublish";
  at: string;
  codes: string[];
}

// An entry as getDraft reads it. A content type with a field of its own called publishGate or refusedSchedule has that field
// instead.
export type Draft<T> = T &
  ("publishGate" extends keyof T ? unknown : { publishGate?: PublishGate | null }) &
  ("refusedSchedule" extends keyof T ? unknown : { refusedSchedule?: RefusedSchedule | null });

export interface Reference<TType extends string = string> {
  id: string;
  type: TType;
}

// A relation as a read gives it: a reference, or the populated entry. A write sends the id.
export type Relation<TEntry, TType extends string = string> = Reference<TType> | (TEntry & Reference<TType>);

// A media field as a read gives it: a reference { id, type: "media" }, or the populated asset. A write sends the id.
export interface MediaReference extends Reference<"media"> {
  fileName?: string;
  mimeType?: string;
  size?: number;
  width?: number | null;
  height?: number | null;
  title?: string | null;
  alt?: string | null;
  caption?: string | null;
  credit?: string | null;
  focalPoint?: { x: number; y: number } | null;
  urls?: MediaUrls | null;
}

export interface MediaUrls {
  original?: string;
  presets?: Record<string, string>;
  template?: string;
  // Transform URLs of an image at the site's responsive widths, narrowest first, for a srcset.
  sources?: MediaSource[];
}

export interface MediaSource {
  url: string;
  width: number;
}

export interface RichTextMark {
  type: string;
  attrs?: Record<string, unknown>;
}

export interface RichTextNode {
  type: string;
  attrs?: Record<string, unknown>;
  content?: RichTextNode[];
  marks?: RichTextMark[];
  text?: string;
}

// A ProseMirror document, or the HTML or Markdown that richText=html or markdown asks for.
export type RichText = (RichTextNode & { type: "doc" }) | string;

export interface EntryPage<T> {
  items: T[];
  total?: number | null;
  page?: number | null;
  pageSize?: number | null;
  nextCursor?: string | null;
}

export interface PublishWarning {
  path: string;
  code: string;
  message: string;
  targetType?: string | null;
  targetId?: string | null;
}

export interface PublishResult<T> {
  entry: T;
  warnings: PublishWarning[];
}

// What a write sends for an entry: its fields, with a relation or a media field as an id.
export type Input<T> = { [K in Exclude<keyof T, keyof Entry | "fallbacks">]?: InputValue<T[K]> };

export type InputValue<V> = V extends Reference<string>
  ? string
  : V extends readonly (infer Item)[]
    ? InputValue<Item>[]
    : V extends object
      ? { [K in keyof V]: InputValue<V[K]> }
      : V;
