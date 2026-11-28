using MyFlightbook;
using MyFlightbook.OAuth;
using MyFlightbook.OAuth.Server;
using MySql.Data.MySqlClient;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Web;

/******************************************************
 * 
 * Copyright (c) 2016-2026 MyFlightbook LLC
 * Contact myflightbook-at-gmail.com for more information
 * 
 * The OAuth 2.1 server itself is MyFlightbook.OAuth.Server.OAuthServer; this file holds MyFlightbook's client registry
 * (allowedoauthclients), user authorizations (oauthclientauthorization), and the glue that builds the server.
 *
*******************************************************/

namespace OAuthAuthorizationServer.Code
{
    /// <summary>
    /// An OAuth 2.0 Client that has registered with this Authorization Server.
    /// </summary>
    [Serializable]
    public sealed partial class MFBOauth2Client
    {
        public MFBOauth2Client(string clientIdentifier, string clientSecret, string callback, string name, string scope, string szuser, ClientType clientType = ClientType.Confidential, byte[] logo = null)
        {
            ClientName = name;
            ClientIdentifier = clientIdentifier;
            ClientSecret = clientType == ClientType.Confidential ? clientSecret : string.Empty;
            Callbacks = String.IsNullOrEmpty(callback) ? Array.Empty<string>() : AllowedCallbacksFromString(callback);
            ClientType = clientType;
            Scope = scope;
            OwningUser = szuser;
            Logo = logo;
        }

        private MFBOauth2Client(MySqlDataReader dr) : this((string)dr["ClientID"], (string)dr["ClientSecret"], (string)dr["Callback"], (string)dr["ClientName"], (string)dr["Scopes"], (string)dr["owningUserName"], (ClientType)util.ReadNullableField(dr, "ClientType", 0), (byte[])util.ReadNullableField(dr, "logo", null))
        {
            // Promotion columns are read defensively: this constructor feeds the OAuth server's client cache, so a bad blob
            // (or the columns not existing yet) must never keep clients from loading.
            try
            {
                PromoLive = PartnerPromotion.FromJSON(util.ReadNullableField(dr, "promoLive", null) as string);
                PromoPending = PartnerPromotion.FromJSON(util.ReadNullableField(dr, "promoPending", null) as string);
                PromoStatus = (PromoStatus)Convert.ToInt32(util.ReadNullableField(dr, "promoStatus", 0), CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (ex is IndexOutOfRangeException || ex is InvalidCastException || ex is FormatException)
            {
                PromoLive = PromoPending = null;
                PromoStatus = PromoStatus.None;
            }
        }

        /// <summary>
        /// The server's view of this client.  Pre-registered clients keep today's lenient redirect comparison (host+port+path+query,
        /// case-insensitive), and public ones may still use "plain" PKCE, which the old PKCE proxy accepted.
        /// </summary>
        public OAuthClient ToOAuthClient()
        {
            OAuthClient c = new OAuthClient()
            {
                ClientId = ClientIdentifier,
                ClientName = ClientName,
                IsPublic = ClientType == ClientType.Public,
                ClientSecret = ClientSecret,
                UseLegacyRedirectComparison = true,       // today's lenient host+path+query match
                AllowPlainPkce = ClientType == ClientType.Public
            };
            foreach (string cb in Callbacks) c.RedirectHREFs.Add(cb);
            c.AllowedScopes.UnionWith(OAuthScopes.SplitScopes(Scope));
            return c;
        }

        /// <summary>
        /// Reads all available authorized clients from the database.  NOT CACHED.
        /// </summary>
        /// <returns></returns>
        public static IEnumerable<MFBOauth2Client> GetAvailableClients()
        {
            List<MFBOauth2Client> lst = new List<MFBOauth2Client>();
            new DBHelper("SELECT * FROM allowedoauthclients").ReadRows((comm) => { },
                (dr) => { lst.Add(new MFBOauth2Client(dr)); });
            return lst;
        }

        public static IEnumerable<MFBOauth2Client> GetClientsForUser(string szUser)
        {
            List<MFBOauth2Client> lst = new List<MFBOauth2Client>();
            new DBHelper("SELECT * FROM allowedoauthclients WHERE owningUserName=?user").ReadRows(
                (comm) => { comm.Parameters.AddWithValue("user", szUser); },
                (dr) => { lst.Add(new MFBOauth2Client(dr)); });
            return lst;
        }

        public static IEnumerable<MFBOauth2Client> GetClientByID(string id)
        {
            List<MFBOauth2Client> lst = new List<MFBOauth2Client>();
            new DBHelper("SELECT * FROM allowedoauthclients WHERE ClientID=?id").ReadRows(
                (comm) => { comm.Parameters.AddWithValue("id", id); },
                (dr) => { lst.Add(new MFBOauth2Client(dr)); });
            return lst;
        }

        private void Validate()
        {
            if (String.IsNullOrWhiteSpace(ClientName))
                throw new MyFlightbookValidationException("Client Name cannot be empty");
            if (String.IsNullOrWhiteSpace(ClientSecret) && ClientType == ClientType.Confidential)
                throw new MyFlightbookValidationException("Client secret cannot be empty");
            if (String.IsNullOrWhiteSpace(ClientIdentifier))
                throw new MyFlightbookValidationException("Client identifier cannot be empty");
            if (ClientIdentifier.Contains("://"))
                throw new MyFlightbookValidationException("Client identifier cannot be a URL (URL client IDs are reserved for Client ID Metadata Documents)");
            if (Callbacks == null || !Callbacks.Any())
                throw new MyFlightbookValidationException("Callback URL cannot be empty");
            if (ClientName.CompareCurrentCultureIgnoreCase(OAuth2AuthorizationServer.publicClientProxyID) == 0)
                throw new MyFlightbookValidationException($"Client name cannot be \"{OAuth2AuthorizationServer.publicClientProxyID}\" - that is reserved");

            foreach (string callback in Callbacks)
            {
                if (!callback.StartsWith("https:", StringComparison.OrdinalIgnoreCase) && !callback.StartsWith("com.", StringComparison.OrdinalIgnoreCase))
                    throw new MyFlightbookValidationException(String.Format(CultureInfo.InvariantCulture, "Callback URL {0} is not https", callback));
                if (!Uri.IsWellFormedUriString(callback, UriKind.Absolute))
                    throw new MyFlightbookValidationException(String.Format(CultureInfo.InvariantCulture, "Callback URL {0} is not a valid https URL", callback));
            }


            if (String.IsNullOrWhiteSpace(Scope))
                throw new MyFlightbookValidationException("No scopes provided - this client will not be useful!");

            if (String.IsNullOrWhiteSpace(OwningUser))
                throw new MyFlightbookValidationException("No user provided!!!");

            foreach (MFBOauth2Client client in GetClientByID(ClientIdentifier))
                if (client.OwningUser.CompareCurrentCultureIgnoreCase(OwningUser) != 0)
                    throw new UnauthorizedAccessException("This clientID is already in use by another owner");
        }

        /// <summary>
        /// Saves a client to the database
        /// </summary>
        public void Commit()
        {
            Validate(); // will throw an exception as appropriate
            // NOT "REPLACE INTO": that deletes and re-inserts the row, which would wipe any column not listed here (e.g., the partner promotion)
            DBHelper dbh = new DBHelper(@"INSERT INTO allowedoauthclients SET ClientID=?id, ClientSecret=?secret, CallBack=?callback, ClientName=?name, Scopes=?scopes, owningUserName=?user, ClientType=?clientType, logo=?logo
                ON DUPLICATE KEY UPDATE ClientSecret=?secret, CallBack=?callback, ClientName=?name, Scopes=?scopes, owningUserName=?user, ClientType=?clientType, logo=?logo");
            dbh.DoNonQuery((comm) =>
            {
                comm.Parameters.AddWithValue("id", ClientIdentifier.LimitTo(45));
                comm.Parameters.AddWithValue("secret", ClientSecret.LimitTo(255));
                comm.Parameters.AddWithValue("callback", CallbacksAsString.LimitTo(1024));
                comm.Parameters.AddWithValue("name", ClientName.LimitTo(255));
                comm.Parameters.AddWithValue("scopes", Scope.LimitTo(255));
                comm.Parameters.AddWithValue("user", OwningUser.LimitTo(255));
                comm.Parameters.AddWithValue("clientType", (int)ClientType);
                comm.Parameters.AddWithValue("logo", Logo);
            });
            OAuth2AuthorizationServer.RefreshClients();
        }

        /// <summary>
        /// Deletes the specified client.  Owning user MUST be passed too, as a security precaution.
        /// </summary>
        /// <param name="id"></param>
        /// <param name="user"></param>
        public static void DeleteForUser(string id, string user)
        {
            if (id == null)
                throw new ArgumentNullException(nameof(id));
            if (user == null)
                throw new ArgumentNullException(nameof(user));

            DBHelper dbh = new DBHelper("DELETE FROM allowedoauthclients WHERE owningUserName=?user AND ClientID=?id");
            dbh.DoNonQuery((comm) =>
            {
                comm.Parameters.AddWithValue("user", user);
                comm.Parameters.AddWithValue("id", id);
            });
            OAuth2AuthorizationServer.RefreshClients();
        }
        #region Partner gallery promotion
        private void CommitPromotion()
        {
            new DBHelper("UPDATE allowedoauthclients SET promoLive=?live, promoPending=?pending, promoStatus=?status WHERE ClientID=?id").DoNonQuery((comm) =>
            {
                comm.Parameters.AddWithValue("live", (object)PromoLive?.ToJSON() ?? DBNull.Value);
                comm.Parameters.AddWithValue("pending", (object)PromoPending?.ToJSON() ?? DBNull.Value);
                comm.Parameters.AddWithValue("status", (int)PromoStatus);
                comm.Parameters.AddWithValue("id", ClientIdentifier);
            });
            OAuth2AuthorizationServer.RefreshClients();
        }

        /// <summary>
        /// Submits a new or edited promotion for review.  Any existing live promotion stays live until this one is approved.
        /// </summary>
        public void SubmitPromotion(PartnerPromotion promo)
        {
            if (promo == null)
                throw new ArgumentNullException(nameof(promo));
            promo.Validate();   // throws as appropriate
            promo.SubmittedUtc = DateTime.UtcNow;
            promo.ReviewNote = null;
            PromoPending = promo;
            PromoStatus = PromoStatus.Pending;
            CommitPromotion();
        }

        /// <summary>
        /// Approves the pending promotion, replacing the live one.
        /// </summary>
        public void ApprovePromotion()
        {
            if (PromoPending == null)
                throw new InvalidOperationException("No pending promotion to approve");
            PromoPending.ReviewNote = null;
            PromoLive = PromoPending;
            PromoPending = null;
            PromoStatus = PromoStatus.None;
            CommitPromotion();
        }

        /// <summary>
        /// Rejects the pending promotion.  It's kept (with the note) so that the partner can see why and fix it; the live promotion, if any, is unaffected.
        /// </summary>
        public void RejectPromotion(string reviewNote)
        {
            if (PromoPending == null)
                throw new InvalidOperationException("No pending promotion to reject");
            PromoPending.ReviewNote = (reviewNote ?? string.Empty).Trim().LimitTo(1000);
            PromoStatus = PromoStatus.Rejected;
            CommitPromotion();
        }

        /// <summary>
        /// Removes the client from the gallery altogether (live and pending).  No review needed.
        /// </summary>
        public void Unlist()
        {
            PromoLive = PromoPending = null;
            PromoStatus = PromoStatus.None;
            CommitPromotion();
        }

        /// <summary>
        /// The approved promotion that the gallery shows, if any.
        /// </summary>
        public PartnerPromotion PromoLive { get; private set; }

        /// <summary>
        /// A submitted (or rejected) promotion awaiting action
        /// </summary>
        public PartnerPromotion PromoPending { get; private set; }

        public PromoStatus PromoStatus { get; private set; }

        /// <summary>
        /// True if the client appears in the partner gallery: it needs an approved promotion AND a logo.
        /// </summary>
        public bool IsListed { get { return PromoLive != null && (Logo?.Length ?? 0) > 0; } }
        #endregion

        #region Properties
        public string ClientIdentifier { get; set; }
        public string ClientName { get; set; }
        public string ClientSecret { get; set; }

        /// <summary>
        /// Allowed callbacks.  Each must be a valid URL
        /// </summary>
        public IEnumerable<string> Callbacks { get; set; }

        public string CallbacksAsString
        {
            get { return Callbacks == null ? string.Empty : String.Join(" ", Callbacks); }
        }

        /// <summary>
        /// Set of scopes, space delimited
        /// </summary>
        public string Scope { get; set; }

        /// <summary>
        /// Is this a public or a confidential client?  Public clients have no secret and must use PKCE; confidential clients MUST use their secret
        /// </summary>
        public ClientType ClientType { get; set; }

        /// <summary>
        /// Username of the owning user for this client
        /// </summary>
        public string OwningUser { get; set; }

        /// <summary>
        /// PNG file for a logo
        /// </summary>
        public byte[] Logo { get; set; }

        private Uri AuthLinkForCallback(string szCallback)
        {
            if (szCallback == null)
                throw new ArgumentNullException(nameof(szCallback));
            return String.Format(CultureInfo.InvariantCulture, "~/mvc/oAuth/Authorize?client_id={0}&redirect_uri={1}&scope={2}&response_type=code",
                        WebUtility.UrlEncode(ClientIdentifier),
                        WebUtility.UrlEncode(szCallback),
                        WebUtility.UrlEncode(Scope)).ToAbsoluteURL(util.RequestContext.CurrentRequestUrl);
        }

        /// <summary>
        /// Allowed callbacks asn an enumerable list
        /// </summary>
        public IDictionary<string, Uri> AuthLinks
        {
            get
            {
                Dictionary<string, Uri> links = new Dictionary<string, Uri>();
                if (Callbacks != null)
                {
                    foreach (string sz in Callbacks)
                        links[sz] = AuthLinkForCallback(sz);
                }
                return links;
            }
        }
        #endregion

        private const char charCallBackSeparator = ' ';
        public static IEnumerable<string> AllowedCallbacksFromString(string sz)
        {
            return sz?.Split(new char[] { charCallBackSeparator, '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }
    }

    public enum PromoStatus { None = 0, Pending = 1, Rejected = 2 }

    /// <summary>
    /// Promotional content for the partner gallery.  Deliberately plain text: it is HTML-encoded on display, never rendered as markup.
    /// Stored as JSON in allowedoauthclients (promoLive / promoPending), so fields can be added later without a schema change.
    /// </summary>
    [Serializable]
    public class PartnerPromotion
    {
        public const int MaxHeadlineLength = 60;
        public const int MaxDescriptionLength = 400;

        public string Headline { get; set; }
        public string Description { get; set; }
        public string TargetHREF { get; set; }
        public DateTime? SubmittedUtc { get; set; }

        /// <summary>
        /// Set when a submission is rejected, so the partner can see why.
        /// </summary>
        public string ReviewNote { get; set; }

        public void Validate()
        {
            Headline = (Headline ?? string.Empty).Trim();
            Description = (Description ?? string.Empty).Trim().Replace("\r\n", "\n");
            TargetHREF = (TargetHREF ?? string.Empty).Trim();

            if (Headline.Length == 0)
                throw new MyFlightbookValidationException("Please provide a headline");
            if (Headline.Length > MaxHeadlineLength)
                throw new MyFlightbookValidationException($"Headline is limited to {MaxHeadlineLength} characters");
            if (Description.Length == 0)
                throw new MyFlightbookValidationException("Please provide a description");
            if (Description.Length > MaxDescriptionLength)
                throw new MyFlightbookValidationException($"Description is limited to {MaxDescriptionLength} characters");
            if (!Uri.TryCreate(TargetHREF, UriKind.Absolute, out Uri uri) || uri.Scheme != Uri.UriSchemeHttps || TargetHREF.Length > 1024)
                throw new MyFlightbookValidationException("The link must be a valid https URL");
        }

        public string ToJSON()
        {
            return JsonConvert.SerializeObject(this, new JsonSerializerSettings() { NullValueHandling = NullValueHandling.Ignore });
        }

        /// <summary>
        /// Never throws; returns null for empty or unreadable JSON.
        /// </summary>
        public static PartnerPromotion FromJSON(string szJSON)
        {
            if (String.IsNullOrWhiteSpace(szJSON))
                return null;
            try
            {
                return JsonConvert.DeserializeObject<PartnerPromotion>(szJSON);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Keeps track of issued client authorizations
    /// </summary>
    public class MFBOauthClientAuth
    {
        public MFBOauthClientAuth() { }

        public MFBOauthClientAuth(MySqlDataReader dr) : this()
        {
            if (dr == null)
                throw new ArgumentNullException(nameof(dr));
            AuthorizationId = Convert.ToInt32(dr["AuthorizationId"], CultureInfo.InvariantCulture);
            CreatedOnUtc = Convert.ToDateTime(dr["CreatedOnUtc"], CultureInfo.InvariantCulture);
            ClientId = Convert.ToString(dr["ClientId"], CultureInfo.InvariantCulture);
            UserId = Convert.ToString(dr["UserId"], CultureInfo.InvariantCulture);
            Scope = Convert.ToString(dr["Scope"], CultureInfo.InvariantCulture);
            ExpirationDateUtc = Convert.ToDateTime(dr["ExpirationDateUtc"], CultureInfo.InvariantCulture);
            ClientName = (string)dr["ClientName"];
        }

        #region properties
        public int AuthorizationId { get; set; }
        public DateTime CreatedOnUtc { get; set; }
        public string ClientId { get; set; }

        public string ClientName { get; set; }
        public string UserId { get; set; }
        public string Scope { get; set; }
        public DateTime ExpirationDateUtc { get; set; }
        #endregion

        public Boolean fCommit()
        {
            DBHelper dbh = new DBHelper("INSERT INTO oauthclientauthorization SET AuthorizationId=?authid, CreatedOnUtc=NOW(), ClientId=?clientId, UserId=?userId, Scope=?scope, ExpirationDateUtc=?expDate");
            bool fResult = dbh.DoNonQuery((comm) =>
                {
                    comm.Parameters.AddWithValue("authid", AuthorizationId);
                    comm.Parameters.AddWithValue("clientId", ClientId);
                    comm.Parameters.AddWithValue("userId", UserId);
                    comm.Parameters.AddWithValue("scope", Scope);
                    comm.Parameters.AddWithValue("expDate", ExpirationDateUtc);
                });
            if (fResult)
            {
                AuthorizationId = dbh.LastInsertedRowId;
                CreatedOnUtc = DateTime.UtcNow;
            }
            return fResult;
        }

        public static IEnumerable<MFBOauthClientAuth> GrantedAuths(string clientID, DateTime issuedUtc, string username)
        {
            List<MFBOauthClientAuth> lst = new List<MFBOauthClientAuth>();

            DBHelper dbh = new DBHelper("SELECT oca.*, aoc.ClientName FROM oauthclientauthorization oca INNER JOIN allowedoauthclients aoc ON oca.ClientId=aoc.clientid WHERE oca.clientID=?clientId AND createdonUTC < ?issuedUtc AND (ExpirationDateUtc IS NULL OR ExpirationDateUtc > utc_timestamp()) AND userID=?uname");
            dbh.ReadRows((comm) =>
                {
                    comm.Parameters.AddWithValue("clientId", clientID);
                    comm.Parameters.AddWithValue("issuedUtc", issuedUtc);
                    comm.Parameters.AddWithValue("uname", username);
                },
                (dr) => { lst.Add(new MFBOauthClientAuth(dr)); });
            return lst;
        }

        /// <summary>
        /// Retrieve a list of all granted authorizations for a user.  This is grouped by clientID, so it could represent multiple rows in a single one.
        /// </summary>
        /// <param name="username">The user</param>
        /// <returns>A list of gratned auths</returns>
        public static IEnumerable<MFBOauthClientAuth> GrantedAuthsForUser(string username)
        {
            List<MFBOauthClientAuth> lst = new List<MFBOauthClientAuth>();

            DBHelper dbh = new DBHelper(@"SELECT 
    0 AS AuthorizationID,
    ANY_VALUE(CreatedOnUtc) AS CreatedOnUTC,
    oca.ClientId,
    oca.UserId,
    ANY_VALUE(oca.Scope) AS Scope,
    ANY_VALUE(oca.ExpirationDateUtc) AS ExpirationDateUtc,
    aoc.ClientName
FROM
    oauthclientauthorization oca
        INNER JOIN
    allowedoauthclients aoc ON oca.ClientId = aoc.clientid
WHERE
    (ExpirationDateUtc IS NULL
        OR ExpirationDateUTC > UTC_TIMESTAMP())
        AND userID = ?uname
GROUP BY clientID;");
            dbh.ReadRows((comm) => { comm.Parameters.AddWithValue("uname", username); },
                (dr) => { lst.Add(new MFBOauthClientAuth(dr)); });
            return lst;
        }

        /// <summary>
        /// Delete all authorizations for a particular client for a particular user
        /// </summary>
        /// <param name="username">The user name</param>
        /// <param name="clientID">The client</param>
        public static void RevokeAuthorization(string username, string clientID)
        {
            DBHelper dbh = new DBHelper("DELETE FROM oauthclientauthorization WHERE userID=?uname AND clientID=?clientID");
            dbh.DoNonQuery((comm) => { comm.Parameters.AddWithValue("uname", username); comm.Parameters.AddWithValue("clientID", clientID); });

            // New-format tokens die immediately.  (Legacy DNOA tokens die too: they require a live authorization row.)
            MySqlOAuthServerStore.RevokeTokensForUserAndClient(username, clientID);
        }
    }

    /// <summary>
    /// Builds MyFlightbook's OAuth server (MyFlightbook.OAuth.Server.OAuthServer) and holds the remaining DotNetOpenAuth-era compatibility pieces.
    /// </summary>
    public static class OAuth2AuthorizationServer
    {
        /// <summary>
        /// The client ID of the old PKCE proxy.  Refresh tokens minted through it carry this ID instead of the real client's; the server
        /// accepts them only from a public client that holds a live authorization for the user.
        /// </summary>
        public const string publicClientProxyID = "publicClientProxy";

        private static List<MFBOauth2Client> _lstClients = new List<MFBOauth2Client>(MFBOauth2Client.GetAvailableClients());

        public static void RefreshClients()
        {
            _lstClients = new List<MFBOauth2Client>(MFBOauth2Client.GetAvailableClients());
        }

        /// <summary>
        /// Minimum number of listed partners before the gallery (and its header promotion) goes public.
        /// </summary>
        public const int MinPartnersForGallery = 5;

        private static uint StableHash(string sz)
        {
            uint h = 2166136261;    // FNV-1a; String.GetHashCode isn't guaranteed stable across processes
            foreach (char c in sz ?? string.Empty)
                h = (h ^ c) * 16777619;
            return h;
        }

        /// <summary>
        /// Clients that appear in the partner gallery, in an order that's shuffled daily (so nobody is always first) but stable within a day.
        /// Comes from the in-memory client cache - no database hit.
        /// </summary>
        public static IEnumerable<MFBOauth2Client> ListedPartners
        {
            get
            {
                string szDay = DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                return _lstClients.Where(c => c.IsListed).OrderBy(c => StableHash(szDay + c.ClientIdentifier)).ToList();
            }
        }

        /// <summary>
        /// Is the partner gallery public yet?
        /// </summary>
        public static bool PartnerGalleryIsLive
        {
            get { return _lstClients.Count(c => c.IsListed) >= MinPartnersForGallery; }
        }

        /// <summary>
        /// Looks up a registered client (case-insensitive, as before).  Returns null if not found (or if, somehow, ambiguous).
        /// </summary>
        public static MFBOauth2Client RegisteredClient(string clientId)
        {
            List<MFBOauth2Client> lst = _lstClients.FindAll(ic => ic.ClientIdentifier.CompareOrdinalIgnoreCase(clientId) == 0);
            return lst.Count == 1 ? lst[0] : null;
        }

        /// <summary>
        /// The scopes MyFlightbook defines (MFBOAuthScope, minus "none")
        /// </summary>
        public static IEnumerable<string> SupportedScopes
        {
            get { return Enum.GetNames(typeof(Services.MFBOAuthScope)).Where(s => s != Services.MFBOAuthScope.none.ToString()); }
        }

        private static readonly IOAuthClientRegistry _registry = new CompositeClientRegistry(id => RegisteredClient(id)?.ToOAuthClient(), null);  // null => no metadata-document (MCP) clients yet

        /// <summary>
        /// Builds the server for the current request.  Cheap (no I/O); the issuer and endpoints follow the host the request came in on.
        /// </summary>
        public static OAuthServer ServerForRequest(HttpRequestBase request)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));

            OAuthServerOptions options = new OAuthServerOptions()
            {
                Issuer = request.Url.GetLeftPart(UriPartial.Authority),
                AuthorizationEndpoint = "~/mvc/oAuth/Authorize".ToAbsoluteURL(request),
                TokenEndpoint = "~/mvc/oAuth/OAuthToken".ToAbsoluteURL(request),
                RevocationEndpoint = "~/mvc/oAuth/Revoke".ToAbsoluteURL(request),
                LegacyProxyClientId = publicClientProxyID,
                OnLegacyTokenUsed = (kind, clientId, user) => MyFlightbook.SharedUtility.EventRecorder.EventRecorder.LogCall("Legacy (DotNetOpenAuth) OAuth {kind} token used: client {client}, user {user}", kind, clientId, user)
            };
            options.Resources.Add("~/mvc/oAuth/OAuthResource".ToAbsoluteURL(request).AbsoluteUri);  // the MyFlightbook API
            options.ScopesSupported.UnionWith(SupportedScopes);

            return new OAuthServer(options, new MySqlOAuthServerStore(), _registry);
        }
    }
}
