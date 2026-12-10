namespace OMTS.Infrastructure.Messaging;

/// <summary>"Email" section. Credentials come from user-secrets or environment variables only.</summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";
    public const string SmtpProvider = "Smtp";
    public const string FakeProvider = "Fake";

    public string Provider { get; set; } = SmtpProvider;
    public SmtpOptions Smtp { get; set; } = new();
    public FakeSenderOptions Fake { get; set; } = new();
}

public sealed class SmtpOptions
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;

    /// <summary>
    /// <c>StartTls</c> (port 587, required), <c>SslOnConnect</c> (port 465) or <c>None</c> (plain local test
    /// servers; refused outside Development because credentials would travel in clear text).
    /// </summary>
    public SmtpSecurity Security { get; set; } = SmtpSecurity.StartTls;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string FromAddress { get; set; } = string.Empty;
    public string FromName { get; set; } = "OMTS";
    public int TimeoutSeconds { get; set; } = 15;
}

public enum SmtpSecurity
{
    StartTls,
    SslOnConnect,
    None,
}

/// <summary>"Sms" section. Only the fake exists until the real SMS provider ticket; "None" sends nothing.</summary>
public sealed class SmsOptions
{
    public const string SectionName = "Sms";
    public const string FakeProvider = "Fake";
    public const string NoneProvider = "None";
    public const int MinMandatoryTimeoutSeconds = 1;
    public const int MaxMandatoryTimeoutSeconds = 60;

    public string Provider { get; set; } = NoneProvider;
    public FakeSenderOptions Fake { get; set; } = new();

    /// <summary>
    /// The longest the answer of a business action waits for the SMS of its mandatory notifications, from
    /// <see cref="MinMandatoryTimeoutSeconds"/> to <see cref="MaxMandatoryTimeoutSeconds"/>; checked at startup.
    /// </summary>
    public int MandatoryTimeoutSeconds { get; set; } = 5;
}

/// <summary>"Push" section: "Zns" rings phones through the Zalo Official Account, "Fake" keeps a dev inbox, "None" sends nothing.</summary>
public sealed class PushOptions
{
    public const string SectionName = "Push";
    public const string FakeProvider = "Fake";
    public const string NoneProvider = "None";
    public const string ZnsProvider = "Zns";

    public string Provider { get; set; } = NoneProvider;
    public FakeSenderOptions Fake { get; set; } = new();
}

public sealed class FakeSenderOptions
{
    /// <summary>Recipients (phone numbers, emails or account ids) that get a failed result, for tests.</summary>
    public List<string> FailFor { get; set; } = [];
}
