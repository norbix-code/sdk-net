using System.Runtime.CompilerServices;

// The two client packages read the internal sign-out state of
// NorbixClientOptions (KeyBlocked). Nothing of it is public API.
[assembly: InternalsVisibleTo("Norbix.Api")]
[assembly: InternalsVisibleTo("Norbix.Hub")]
