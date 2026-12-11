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

/// <summary>How a link authenticates upstream. Personal keys are an import-only migration path.</summary>
public enum CredentialKind
{
    OAuth,
    PersonalKey,
}

public enum DeviceCodeState
{
    Pending,
    Approved,
    Denied,
    Consumed,
}

public enum QuotaKind
{
    /// <summary>One data call against the per-user daily allowance.</summary>
    DataUser,

    /// <summary>One data call against the app-wide daily allowance.</summary>
    DataApp,

    /// <summary>One token exchange against the per-user hourly allowance.</summary>
    ExchangeUser,

    /// <summary>One token exchange against the app-wide hourly allowance.</summary>
    ExchangeApp,
}
