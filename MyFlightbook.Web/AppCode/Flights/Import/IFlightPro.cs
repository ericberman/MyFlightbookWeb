using System;
using System.Collections.Generic;

/******************************************************
 * 
 * Copyright (c) 2026 MyFlightbook LLC
 * Contact myflightbook-at-gmail.com for more information
 *
*******************************************************/

namespace MyFlightbook.ImportFlights
{
    [Serializable]
    public class FlightProFlightsResult
    {
        public IEnumerable<FlightProFlight> flights { get; set; } = Array.Empty<FlightProFlight>();
        public string next_cursor { get; set; }
    }

    [Serializable]
    public class FlightProFlight : ExternalFormat
    {
        #region Properties
        public string id { get; set; }
        public DateTime date { get; set; }
        public string flight_number { get; set; }
        public string dep_airport { get; set; }
        public string dep_airport_icao { get; set; }
        public string arr_airport { get; set; }
        public string arr_airport_icao { get; set; }
        public string dep_timezone { get; set; }
        public string arr_timezone { get; set; }
        public string aircraft_type { get; set; }
        public string tail_number { get; set; }
        public DateTime? scheduled_out_utc { get; set; }
        public DateTime? scheduled_in_utc { get; set; }
        public DateTime? actual_out_utc { get; set; }
        public DateTime? actual_in_utc { get; set; }
        public DateTime? actual_off_utc { get; set; }
        public DateTime? actual_on_utc { get; set; }
        public int block_minutes { get; set; }
        public int air_minutes { get; set; }
        public int pic_minutes { get; set; }
        public int sic_minutes { get; set; }
        public int night_minutes { get; set; }
        public int cross_country_minutes { get; set; }
        public int cross_country_night_minutes { get; set; }
        public int actual_instrument_minutes { get; set; }
        public int simulated_instrument_minutes { get; set; }
        public int ifr_minutes { get; set; }
        public int day_landings { get; set; }
        public int night_landings { get; set; }
        public int approaches { get; set; }
        public string[] approach_types { get; set; }
        public int holds { get; set; }
        public int go_arounds { get; set; }
        public string dep_runway { get; set; }
        public string arr_runway { get; set; }
        public string route { get; set; }
        public string remarks { get; set; }
        public string source { get; set; }
        public DateTime? created_at { get; set; }
        public DateTime? updated_at { get; set; }
        #endregion

        public override LogbookEntry ToLogbookEntry()
        {
            PendingFlight le = new PendingFlight()
            {
                Route = String.Join(Resources.LocalizedText.LocalizedSpace, new string[] { String.IsNullOrEmpty(dep_airport_icao) ? dep_airport ?? string.Empty : dep_airport_icao, route, String.IsNullOrEmpty(arr_airport_icao) ? arr_airport : arr_airport_icao ?? string.Empty }).Trim(),
                TailNumDisplay = tail_number ?? string.Empty,
                ModelDisplay = aircraft_type,
                Date = date,
                TotalFlightTime = block_minutes / 60.0M,
                PIC = pic_minutes / 60.0M,
                SIC = sic_minutes / 60.0M,
                Nighttime = night_minutes / 60.0M,
                CrossCountry = cross_country_minutes / 60.0M,
                IMC = actual_instrument_minutes / 60.0M,
                SimulatedIFR = simulated_instrument_minutes / 60.0M,
                FullStopLandings = day_landings,
                NightLandings = night_landings,
                Approaches = approaches,
                fHoldingProcedures = holds > 0,
                Comment = remarks ?? string.Empty,
                FlightStart = actual_off_utc ?? DateTime.MinValue,
                FlightEnd = actual_on_utc ?? DateTime.MinValue
            };

            le.CustomProperties.SetItems(new CustomFlightProperty[] {
                CustomFlightProperty.PropertyWithValue(CustomPropertyType.KnownProperties.IDPropFlightNumber, flight_number),
                CustomFlightProperty.PropertyWithValue(CustomPropertyType.KnownProperties.IDBlockOut, (DateTime) (actual_out_utc ?? DateTime.MinValue), true),
                CustomFlightProperty.PropertyWithValue(CustomPropertyType.KnownProperties.IDBlockIn, (DateTime) (actual_in_utc ?? DateTime.MinValue), true),
                CustomFlightProperty.PropertyWithValue(CustomPropertyType.KnownProperties.IDPropScheduledDeparture, (DateTime) (scheduled_out_utc ?? DateTime.MinValue), true),
                CustomFlightProperty.PropertyWithValue(CustomPropertyType.KnownProperties.IDPropScheduledArrival, (DateTime) (scheduled_in_utc ?? DateTime.MinValue), true),
                CustomFlightProperty.PropertyWithValue(CustomPropertyType.KnownProperties.IDPropIFRTime, (int) (ifr_minutes / 60)),
                CustomFlightProperty.PropertyWithValue(CustomPropertyType.KnownProperties.IDPropApproachName, String.Join(" ", approach_types)),
                CustomFlightProperty.PropertyWithValue(CustomPropertyType.KnownProperties.IDPropGoAround, go_arounds),
                CustomFlightProperty.PropertyWithValue(CustomPropertyType.KnownProperties.IDPropRunwaysUsed, String.Join(" ", new string[] { dep_runway, arr_runway }))
            });

            return le;
        }
    }
}