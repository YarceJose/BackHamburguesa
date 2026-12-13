namespace Infrastructure.Security;

public static class SessionClaims
{
    /// <summary>JWT claim with the user's security stamp at sign-in time.</summary>
    public const string Stamp = "stamp";

    /// <summary>JWT claim with the id of the persisted <c>UserSession</c> (one per device).</summary>
    public const string SessionId = "sid";
}
