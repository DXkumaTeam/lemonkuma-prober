namespace Lemonkuma.Prober.Persistence;

public enum Scope
{
    ProfileRead,
    RecordsRead,
    RecordsWrite,
    SyncTrigger,
}

public enum ReviewState
{
    Pending,
    Approved,
    Rejected,
}

public enum DeploymentKind
{
    Confidential,
    Public,
}

public enum ProviderLinkState
{
    Active,
    NeedsBinding,
    NeedsReexchange,
    NeedsPermission,
    Revoked,
}

public enum DeviceCodeState
{
    Pending,
    Approved,
    Denied,
    Consumed,
}
