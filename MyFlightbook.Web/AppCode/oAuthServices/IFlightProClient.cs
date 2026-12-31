using MyFlightbook.ImportFlights;
using MyFlightbook.OAuth;
using MyFlightbook.Telemetry;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.Net.Http;
using System.Threading.Tasks;
using System.Web;

/******************************************************
 * 
 * Copyright (c) 2024-2026 MyFlightbook LLC
 * Contact myflightbook-at-gmail.com for more information
 *
*******************************************************/

namespace MyFlightbook.OAuth.FlightPro
{
    public class IFlightProClient : OAuthClientBase, IExternalFlightSource
    {
        private const string authEndpoint = "https://iflightpro.com/oauth/authorize";
        private const string tokenEndpoint = "https://iflightpro.com/oauth/token";
        private const string flightsEndpoint = "https://iflightpro.com/api/v1/flights";
        public const string AccessTokenPrefKey = "IFlightProAuthToken";
        public const string LastAccessPrefKey = "IFlightProLastDate";

        #region IExternalFlightSource
        async Task<string> IExternalFlightSource.ImportFlights(string username, DateTime? startDate, DateTime? endDate, bool fAutofill, HttpRequestBase request)
        {
            try
            {
                if (AuthState == null)
                    throw new UnauthorizedAccessException("No iFlight Pro Authorization State");

                if (!CheckAccessToken() && !String.IsNullOrEmpty(AuthState.RefreshToken))
                {
                    Profile pf = Profile.GetUser(username);
                    try
                    {
                        AuthState = await RefreshAccessToken(AuthState.RefreshToken, AuthState.Callback.ToString());
                        pf.SetPreferenceForKey(AccessTokenPrefKey, AuthState);
                    }
                    catch (Exception ex) when (ex.IsNonFatal())
                    {
                        // Issue # 1403 - refresh token only lasts for 3 months, if not used.  So clear the authorization and tell the user.
                        return Branding.ReBrand(Resources.LogbookEntry.IFlightProRefreshFailed);
                    }
                }

                IEnumerable<PendingFlight> _ = await FlightsFromDate(username, startDate, endDate, fAutofill);
                return string.Empty;
            }
            catch (Exception ex) when (ex.IsNonFatal())
            {
                return ex.Message;
            }
        }

        // TODO: can this be shared with FlightCrewViewClient?  It's almost identical, except for the endpoint and the result type.
        protected async Task<IEnumerable<PendingFlight>> FlightsFromDate(string szUser, DateTime? dtFrom, DateTime? dtTo, bool fAutofill)
        {
            NameValueCollection nvc = HttpUtility.ParseQueryString(string.Empty);
            if (dtFrom.HasValue && dtFrom.Value.HasValue())
                nvc["start"] = dtFrom.Value.Date.YMDString();
            if (dtTo.HasValue && dtTo.Value.HasValue())
                nvc["end"] = dtTo.Value.YMDString();
            string endpoint = String.Format(CultureInfo.InvariantCulture, "{0}?{1}", flightsEndpoint, nvc.ToString());

            string nextCursor = string.Empty;

            List<PendingFlight> lstFlights = new List<PendingFlight>();

            while (nextCursor != null)
            {
                IEnumerable<PendingFlight> lstNew = (IEnumerable<PendingFlight>)await SharedHttpClient.GetResponseForAuthenticatedUri(new Uri(endpoint), AuthState.AccessToken, HttpMethod.Get, null, (response) =>
                {
                    string szResult = response.Content.ReadAsStringAsync().Result;
                    response.EnsureSuccessStatusCode();

                    FlightProFlightsResult fr = JsonConvert.DeserializeObject<FlightProFlightsResult>(szResult);

                    nextCursor = String.IsNullOrEmpty(fr.next_cursor) ? null : fr.next_cursor;

                    List<PendingFlight> lst = new List<PendingFlight>();
                    foreach (FlightProFlight fcvf in fr.flights)
                    {
                        PendingFlight pf = fcvf.ToLogbookEntry() as PendingFlight;
                        pf.User = szUser;

                        pf.MapTail();   // Map the display tail to a user aircraft.

                        // Date is likely UTC at this point because it comes from a UTC value like departure time.
                        // Autofill will reset it to match the first (pseudo) time stamp, using the AutoFillOptions offset, but that's
                        // generally a bad offset to use because that's global, not based on the departure airport.
                        if (pf.CustomProperties.PropertyExistsWithID(CustomPropertyType.KnownProperties.IDPropDeadhead))
                        {
                            pf.TotalFlightTime = pf.PIC = pf.SIC = pf.Nighttime = 0;
                            pf.Landings = pf.Approaches = pf.FullStopLandings = pf.NightLandings = 0;
                        }
                        else if (fAutofill)
                        {
                            DateTime dtSave = pf.Date;
                            using (FlightData fd = new FlightData())
                                fd.AutoFill(pf, AutoFillOptions.DefaultOptionsForUser(String.IsNullOrEmpty(szUser) ? null : Profile.GetUser(szUser)));
                            pf.Date = dtSave;
                        }

                        lst.Add(pf);
                        pf.Commit();
                    }

                    return lst;
                });
                lstFlights.AddRange(lstNew);
            }

            return lstFlights;
        }
        #endregion

        public IFlightProClient() : base("iFlightProClientID", "iFlightProClientSecret", authEndpoint, tokenEndpoint, null, null, null)
        {
        }

        public IFlightProClient(IAuthorizationState authstate) : this()
        {
            AuthState = authstate;
        }
    }
}