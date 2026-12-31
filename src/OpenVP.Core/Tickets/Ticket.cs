using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenVP.Core.Tickets;

/// <summary>A run of a room check that failed: the evidence is the run's report.</summary>
public sealed record TicketRun(string Id, string Check, DateTimeOffset Time);

/// <summary>A room check (or replayed recording) that failed since the ticket was opened.</summary>
public sealed record TicketCheck(string Kind, string Id, string Name);

/// <summary>What an AI assistant thinks is wrong. It is always shown and sent as <see cref="TicketBody.AiLabel"/>.</summary>
public sealed record TicketCause(string Text, string By, DateTimeOffset Time)
{
    public bool AiWritten => true;
}

/// <summary>What the room says about itself when a ticket is opened or updated, in plain words.</summary>
public sealed record TicketFacts(string Room, string Reason, string? NextStep = null, string? PlaybookId = null, string? PlaybookTitle = null, IReadOnlyList<string>? Problems = null, TicketAbout? About = null);

/// <summary>The trouble a ticket is about, as far as the failed test tells: for the fix memory (docs/fix-memory.md). Not sent to the ticket system.</summary>
public sealed record TicketAbout(string? Symptom, string? DeviceId, string? DeviceKind, string? Maker, string? Model);

/// <summary>What the ticket system knows of a ticket. What has to be sent next follows from it, so nothing is lost by a restart or a system that is down.</summary>
public sealed record TicketDelivery
{
    /// <summary>The ticket system said yes to opening it.</summary>
    public bool Created { get; init; }
    /// <summary>The ticket system said yes to resolving it.</summary>
    public bool Closed { get; init; }
    /// <summary>Goes up with every change; <see cref="Sent"/> is the change that arrived last.</summary>
    public int Changes { get; init; }
    public int Sent { get; init; }
    /// <summary>Don't wait for the time between updates.</summary>
    public bool Urgent { get; init; }
    public int Tries { get; init; }
    public DateTimeOffset? NextTry { get; init; }
    public DateTimeOffset? LastSent { get; init; }
    /// <summary>No more tries until something changes or a person asks.</summary>
    public bool GaveUp { get; init; }
    public string? Error { get; init; }
    /// <summary>Which ticket system it was opened in (a hash of the address), so a ticket number is never used in another one.</summary>
    public string? System { get; init; }
}

/// <summary>A room that kept failing its checks. At most one is open per slot. See docs/tickets.md.</summary>
public sealed record Ticket
{
    public const string Open = "open", Resolved = "resolved";

    public string Id { get; init; } = "";
    public int Slot { get; init; }
    public string Room { get; init; } = "";
    public string Status { get; init; } = Open;
    public string Reason { get; init; } = "";
    public DateTimeOffset Opened { get; init; }
    public DateTimeOffset Updated { get; init; }
    public DateTimeOffset? ResolvedAt { get; init; }
    public string? Resolution { get; init; }
    public DateTimeOffset FirstFailed { get; init; }
    public DateTimeOffset LastFailed { get; init; }
    public int Failures { get; init; }
    public string? Program { get; init; }
    public IReadOnlyList<TicketCheck> Checks { get; init; } = [];
    /// <summary>The last failed runs, oldest first.</summary>
    public IReadOnlyList<TicketRun> Runs { get; init; } = [];
    /// <summary>The flight recorder capture made when it was opened, if the recorder was on.</summary>
    public string? Capture { get; init; }
    public IReadOnlyList<string> Problems { get; init; } = [];
    public string? NextStep { get; init; }
    public string? PlaybookId { get; init; }
    public string? PlaybookTitle { get; init; }
    public TicketCause? Cause { get; init; }
    public TicketAbout? About { get; init; }
    /// <summary>The number the ticket system gave it.</summary>
    public string? ExternalId { get; init; }
    public TicketDelivery Delivery { get; init; } = new();

    [JsonIgnore] public bool IsOpen => Status != Resolved;
    [JsonIgnore] public string Title => TicketBody.Cut($"{Room}: {(IsOpen ? Reason : "working again")}", 100);
}

/// <summary>How one kind of event is sent, when the standard POST isn't what the ticket system wants.</summary>
public sealed record TicketRequest
{
    public const string OpenEvent = "open", UpdateEvent = "update", ResolveEvent = "resolve";
    public static readonly string[] Events = [OpenEvent, UpdateEvent, ResolveEvent];

    public string Method { get; init; } = "POST";
    /// <summary>Added to the address; may hold <c>{{externalId}}</c> and <c>{{ticket}}</c>.</summary>
    public string Path { get; init; } = "";
    /// <summary>JSON in which <c>{{names}}</c> are filled in. Null: the standard body.</summary>
    public JsonElement? Body { get; init; }
}

/// <summary>The settings without the address, the signing secret and the header values: those are in the <see cref="Integrations.SecretStore"/>.</summary>
public sealed record TicketSettings
{
    public bool Enabled { get; init; }
    /// <summary>A ticket is opened when a check failed this many times in a row.</summary>
    public int AfterFailures { get; init; } = 2;
    /// <summary>Only for these slots; empty means all.</summary>
    public int[] Slots { get; init; } = [];
    /// <summary>The ticket system gets at most one update in this many minutes. An assistant's note and the end don't wait.</summary>
    public int UpdateMinutes { get; init; } = 60;
    /// <summary>Where the answer has the new ticket's number, like <c>id</c> or <c>result.number</c>.</summary>
    public string IdField { get; init; } = "id";
    public string[] Headers { get; init; } = [];
    public Dictionary<string, TicketRequest> Requests { get; init; } = [];
}

/// <summary>Settings to save; null leaves one as it is. An empty address or secret, or a header without a value, is removed.</summary>
public sealed record TicketSettingsChange
{
    public bool? Enabled { get; init; }
    public int? AfterFailures { get; init; }
    public int[]? Slots { get; init; }
    public int? UpdateMinutes { get; init; }
    public string? IdField { get; init; }
    public Dictionary<string, TicketRequest?>? Requests { get; init; }
    public string? Address { get; init; }
    public string? Secret { get; init; }
    public Dictionary<string, string?>? Headers { get; init; }
}
