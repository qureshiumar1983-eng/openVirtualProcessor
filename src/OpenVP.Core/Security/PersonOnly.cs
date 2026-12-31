namespace OpenVP.Core.Security;

/// <summary>
/// The one rule for what only a person may decide: what strangers get to see or do, what OpenVP may do by itself, and what a person says they looked at. A person is a user who
/// signed in, or somebody at this computer. An API token, the access key (programs and assistants hold it, and it names nobody), an MCP client, a call through the hub and any request
/// that carries a key or token in a header are not, whatever their permissions. Every "is this a person?" asks here.
/// </summary>
public static class PersonOnly
{
    /// <summary>What to do instead, for somebody who only has the access key too.</summary>
    public const string How = "Sign in with your own user name (an Admin can make one on the Security page), or do it on the OpenVP computer itself (sign out of the access key there first).";

    public static bool Is(Principal? p) => WhyNot(p) == null;

    /// <summary>Why this caller doesn't count as a person, with what to do instead, or null when they do.</summary>
    /// <param name="what">What only a person can do, after "Only a person can".</param>
    public static string? WhyNot(Principal? p, string what = "do this") => p switch
    {
        { ViaHub: false, ByProgram: false, Kind: PrincipalKind.User or PrincipalKind.Local } => null,
        { ViaHub: false, Kind: PrincipalKind.Key } => $"Only a person can {what}. The access key doesn't say who you are, and programs use it too. {How}",
        { ViaHub: false, Kind: PrincipalKind.User or PrincipalKind.Local } => $"Only a person can {what}, not a request with a key or token, over MCP or from another computer without signing in. {How}",
        _ => $"Only a person can {what}, not an API token or an assistant. {How}"
    };
}
