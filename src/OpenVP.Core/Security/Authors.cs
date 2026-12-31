namespace OpenVP.Core.Security;

/// <summary>Whose rights something uses that goes on acting without them: a trigger, a schedule, self-healing, a deploy, a script. Saved with it.</summary>
/// <param name="Kind">One of the names below.</param>
/// <param name="Id">The user's or the token's id; null for the others.</param>
/// <param name="Name">For people to read. Never looked up: another account can get the name.</param>
public sealed record Author(string Kind, string? Id, string Name)
{
    public const string User = "user", Token = "token", Key = "key", Local = "local", Hub = "hub";

    /// <summary>Null for nobody.</summary>
    public static Author? Of(Principal? p) => p switch
    {
        null or { Kind: PrincipalKind.Anonymous } => null,
        { ViaHub: true } => new(Hub, null, p.Name),
        { Kind: PrincipalKind.User } => new(User, p.UserId, p.Name),
        { Kind: PrincipalKind.Token } => new(Token, p.TokenId, p.Name),
        { Kind: PrincipalKind.Key } => new(Key, null, p.Name),
        _ => new(Local, null, p.Name)
    };
}

/// <summary>
/// Whether the author of something may still do what it does, asked each time before it acts: the account or token is still there, isn't switched off, revoked or expired, and has the
/// permissions and the slot now. What was saved before OpenVP kept authors has none (null). It goes on, and the setup audit lists it for somebody to take over.
/// </summary>
/// <param name="key">Whether the access key is in use.</param>
/// <param name="local">Whether requests from this computer need no sign-in.</param>
public sealed class Authors(UserStore users, TokenStore tokens, Func<bool>? key = null, Func<bool>? local = null, Func<DateTimeOffset>? clock = null)
{
    /// <summary>What people on the hub may do here now, or null for nothing.</summary>
    public Func<(Scope Scope, IReadOnlyList<int>? Slots)?>? Hub { get; set; }

    /// <summary>Null when they may; else why not, in a sentence.</summary>
    /// <param name="slot">Null when it isn't about one slot: then every slot is needed.</param>
    public string? WhyNot(Author? a, int? slot, IEnumerable<Perm> needs)
    {
        IReadOnlyCollection<Perm> perms;
        IReadOnlyList<int>? slots = null;
        string who;
        switch (a?.Kind)
        {
            case null: return null;
            case Author.User:
                who = $"The account of {a.Name}";
                if (a.Id == null || users.Get(a.Id) is not { } u) return $"{who} was deleted.";
                if (u.Disabled) return $"{who} is switched off.";
                (perms, slots) = (Permissions.ForRole(u.Role), u.Slots);
                break;
            case Author.Token:
                who = $"The API token “{a.Name}”";
                if (a.Id == null || tokens.Get(a.Id) is not { } t) return $"{who} was deleted.";
                if (t.Revoked) return $"{who} was revoked.";
                if (t.Expires <= (clock?.Invoke() ?? DateTimeOffset.UtcNow)) return $"{who} has expired.";
                (perms, slots) = (Permissions.ForScope(t.Scope), t.Slots);
                break;
            case Author.Hub:
                who = "The OpenVP Hub";
                if (Hub?.Invoke() is not { } h) return $"{who} isn't connected to this OpenVP any more.";
                (perms, slots) = (Permissions.ForScope(h.Scope), h.Slots);
                break;
            case Author.Key:
                who = "The access key";
                if (key?.Invoke() == false) return $"{who} isn't used any more.";
                perms = Permissions.ForRole(Role.Admin);
                break;
            case Author.Local:
                who = "Whoever sits at this computer";
                if (local?.Invoke() == false) return "This computer needs a sign-in now, and it was set up without one.";
                perms = Permissions.ForRole(Role.Admin);
                break;
            default: return "Nobody knows who set it up.";
        }
        if (slots != null && (slot is not { } n || !slots.Contains(n))) return slot == null ? $"{who} is limited to some slots now." : $"{who} may not use slot {slot} any more.";
        foreach (var p in needs) if (!perms.Contains(p)) return $"{who} doesn't have the {p} permission any more.";
        return null;
    }

    /// <summary>What is told when something was switched off for that. A single event: it is over once somebody has read it.</summary>
    /// <param name="key">Which one it is, for example <c>trigger:3:0a1b2c3d4e</c>.</param>
    /// <param name="what">At the start of a sentence: "The trigger “Lamp”".</param>
    public static Alerts.AlertCandidate Alert(string key, string what, string why, int? slot, string verb = "was switched off") => new(Alerts.AlertKinds.AutomationOff, $"{Alerts.AlertKinds.AutomationOff}:{key}", Alerts.AlertSeverity.Info,
        $"{what}{(slot is { } n ? $" of slot {n}" : "")} {verb}: a person has to take it over", $"{why} So it no longer acts for them. Somebody who may do what it does can look at it and switch it on; then it is theirs.", slot, true);
}
