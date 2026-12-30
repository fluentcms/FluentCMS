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
