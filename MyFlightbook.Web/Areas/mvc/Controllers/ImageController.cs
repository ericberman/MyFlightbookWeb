using AWSNotifications;
using MyFlightbook.Clubs;
using MyFlightbook.FlightDeckScan;
using MyFlightbook.Geography;
using MyFlightbook.Image;
using MyFlightbook.Instruction;
using MyFlightbook.Payments;
using Newtonsoft.Json;
using OAuthAuthorizationServer.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Web;
using System.Web.Mvc;

/******************************************************
 * 
 * Copyright (c) 2023-2026 MyFlightbook LLC
 * Contact myflightbook-at-gmail.com for more information
 *
*******************************************************/

namespace MyFlightbook.Web.Areas.mvc.Controllers
{
    public class ImageController : AdminControllerBase
    {
        #region image widgets
        [ChildActionOnly]
        public ActionResult ImageSlider(IEnumerable<MFBImageInfo> rgimages, string id)
        {
            if (rgimages.Any())
            {
                ViewBag.sliderID = id;
                ViewBag.images = rgimages;
                return PartialView("_imgSlider");
            }
            else
                return new EmptyResult();
        }
        #endregion

        #region Web Services
        [Authorize]
        [HttpPost]
        [ValidateHeaderAntiForgeryToken]
        public async Task<ActionResult> DeleteImage(MFBImageInfoBase.ImageClass ic, string key, string szThumb, bool fAsAdmin = false)
        {
            return await SafeOp(async () =>
            {
                // First check if this is a pending image
                // No need to do admin check on something that has yet to actually be committed
                MFBPendingImage pf = new List<MFBPendingImage>(MFBPendingImage.PendingImagesInSession()).FirstOrDefault(mfbpf => mfbpf.ThumbnailFile.CompareOrdinal(szThumb) == 0);
                if (pf != null)
                    _ = await pf.DeleteImage();
                else
                {
                    MFBImageInfo mfbii = MFBImageInfo.LoadMFBImageInfo(ic, key, szThumb);

                    // Check ownership.
                    bool fCanActAsAdmin = (fAsAdmin && MyFlightbook.Profile.GetUser(User.Identity.Name).CanManageData);
                    if (!fCanActAsAdmin)
                        ImageAuthorization.ValidateAuth(mfbii, User.Identity.Name, ImageAuthorization.ImageAction.Delete, true);

                    // Images that have been absorbed into image endorsements are managed through those endorsements; delete them first.
                    if (ImageEndorsementManager.IsEndorsementImageClass(ic) && ImageEndorsementManager.IsAbsorbed(ic, key, szThumb))
                        throw new InvalidOperationException(Resources.Endorsements.ImageEndorsementCantDeleteAbsorbed);

                    _ = await mfbii.DeleteImage();
                    ImageEndorsementManager.OnImageDeleted(ic, key, szThumb);
                }
                return new EmptyResult();
            });
        }

        [Authorize]
        [HttpPost]
        [ValidateHeaderAntiForgeryToken]
        public ActionResult AnnotateImage(MFBImageInfoBase.ImageClass ic, string key, string szThumb, string newAnnotation, bool fAsAdmin = false)
        {
            return SafeOp(() =>
            {
                // First check if this is a pending image
                // No need to do admin check on something that has yet to actually be committed
                MFBPendingImage pf = new List<MFBPendingImage>(MFBPendingImage.PendingImagesInSession()).FirstOrDefault(mfbpf => mfbpf.ThumbnailFile.CompareOrdinal(szThumb) == 0);
                if (pf != null)
                    pf.UpdateAnnotation(newAnnotation);
                else
                {
                    MFBImageInfo mfbii = MFBImageInfo.LoadMFBImageInfo(ic, key, szThumb);

                    // Check ownership.
                    bool fCanActAsAdmin = (fAsAdmin && MyFlightbook.Profile.GetUser(User.Identity.Name).CanManageData);
                    if (!fCanActAsAdmin)
                        ImageAuthorization.ValidateAuth(mfbii, User.Identity.Name, ImageAuthorization.ImageAction.Annotate);

                    mfbii.UpdateAnnotation(newAnnotation);
                }
                return new EmptyResult();
            });
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="imageClass"></param>
        /// <param name="szKey"></param>
        /// <param name="altText"></param>
        /// <param name="fCanDelete"></param>
        /// <param name="fCanEdit"></param>
        /// <param name="fCanMakeDefault"></param>
        /// <param name="zoomLinkType"></param>
        /// <param name="fIsDefault"></param>
        /// <param name="confirmText"></param>
        /// <param name="defaultImage"></param>
        /// <param name="onMakeDefault"></param>
        /// <param name="onDelete"></param>
        /// <param name="onAnnotate"></param>
        /// <param name="fIncludeDocs"></param>
        /// <returns></returns>
        [Authorize]
        [HttpPost]
        [ValidateHeaderAntiForgeryToken]
        public ActionResult ImagesForClassAndKey(MFBImageInfoBase.ImageClass imageClass, string szKey, string altText = "", bool fCanDelete = false, bool fCanEdit = false, bool fCanMakeDefault = false, GeoLinkType zoomLinkType = GeoLinkType.None, string confirmText = "", string defaultImage = "", string onMakeDefault = "", string onDelete = "", string onAnnotate = "", bool fIncludeDocs = false, bool fEndorsementTools = false)
        {
            return SafeOp(() =>
            {
                ImageList il = null;
                // Pending Images are special - find them in the session object
                if ((imageClass == MFBImageInfoBase.ImageClass.Flight || imageClass == MFBImageInfoBase.ImageClass.Aircraft || imageClass == MFBImageInfoBase.ImageClass.BasicMed) && szKey.CompareOrdinal((-1).ToString(CultureInfo.InvariantCulture)) == 0)
                    il = new ImageList(MFBPendingImage.PendingImagesInSession().ToArray()) { Class = imageClass };
                else
                {
                    // Viewing is authorized by class+key, so check once up front rather than per image (pending images are in this user's own session)
                    ImageAuthorization.ValidateViewAuth(imageClass, szKey, User.Identity.Name);
                    il = new ImageList(imageClass, szKey);
                    il.Refresh(fIncludeDocs);
                }

                // For the owner's endorsement images, hide images that have been absorbed into image endorsements and add the image-endorsement tools
                IDictionary<string, ImageScanStatus> scanStatus = null;
                if (fEndorsementTools && ImageEndorsementManager.IsEndorsementImageClass(imageClass) && szKey.CompareCurrentCultureIgnoreCase(User.Identity.Name) == 0)
                {
                    il = ImageEndorsementManager.UnabsorbedImages(il);
                    scanStatus = ImageEndorsementManager.ScanStatusForImages(il);
                }
                return ImageListDisplay(il, altText, fCanDelete, fCanEdit, fCanMakeDefault, zoomLinkType, confirmText, defaultImage, onMakeDefault, onDelete, onAnnotate, scanStatus);
            });
        }

        private string ProcessForImageUpload(string txtAuthToken)
        {
            if (!Request.IsSecureConnection)
                throw new HttpException((int)HttpStatusCode.Forbidden, "Image upload MUST be on a secure channel");

            if (ShuntState.IsShunted)
                throw new MyFlightbookException(ShuntState.ShuntMessage);

            if (Request.Files.Count == 0)
                throw new MyFlightbookException(Resources.WebService.errNoImageProvided);

            // FlightDeckScan: let an authenticated browser session (forms-auth cookie) call
            // these upload actions directly too, without a txtAuthToken or OAuth token - this
            // lets the website reuse the same endpoints as the native apps. Purely additive:
            // only triggers when there's no token at all, so existing token/OAuth callers are
            // unaffected.
            if (String.IsNullOrEmpty(txtAuthToken) && User.Identity.IsAuthenticated)
                return User.Identity.Name;

            if (String.IsNullOrEmpty(txtAuthToken))
            {
                // check for an oAuth token
                using (OAuthServiceCall service = new OAuthServiceCall(Request))
                {
                    txtAuthToken = service.GeneratedAuthToken;

                    // Verify that you're allowed to modify images.
                    if (!MFBOauthServer.CheckScope(service.Token.Scope, MFBOAuthScope.images))
                        throw new UnauthorizedAccessException(String.Format(CultureInfo.CurrentCulture, "Requested action requires scope \"{0}\", which is not granted.", MFBOAuthScope.images.ToString()));
                }
            }

            string szUser = MFBWebService.GetEncryptedUser(txtAuthToken);

            if (string.IsNullOrEmpty(szUser))
                throw new MyFlightbookException(Resources.WebService.errBadAuth);

            return szUser;
        }

        [HttpPost]
        public async Task<ActionResult> UploadFlightImage(int idFlight = -1, string txtAuthToken = null, string txtComment = null)
        {
            return await SafeOp(async () =>
            {
                string szUser = ProcessForImageUpload(txtAuthToken);

                if (idFlight <= 0)
                    throw new MyFlightbookException(Resources.WebService.errInvalidFlight);

                LogbookEntry le = new LogbookEntry
                {
                    FlightID = idFlight
                };

                if (!le.FLoadFromDB(le.FlightID, szUser, LogbookEntryCore.LoadTelemetryOption.None))
                    throw new MyFlightbookException(Resources.WebService.errFlightDoesntExist);
                if (le.User != szUser)
                    throw new MyFlightbookException(Resources.WebService.errFlightNotYours);


                foreach (string key in Request.Files.Keys)
                {
                    MFBPostedFile mfbpf = new MFBPostedFile(Request.ImageFile(key));

                    // Check if authorized for videos
                    if (MFBImageInfo.ImageTypeFromFile(mfbpf) == MFBImageInfoBase.ImageFileType.S3VideoMP4 && !EarnedGratuity.UserQualifies(szUser, Gratuity.GratuityTypes.Videos))
                        throw new MyFlightbookException(Branding.ReBrand(Resources.LocalizedText.errNotAuthorizedVideos));

                    LatLong ll = null;
                    string szLat = Request["txtLat"];
                    string szLon = Request["txtLon"];
                    if (!String.IsNullOrEmpty(szLat) && !String.IsNullOrEmpty(szLon))
                        ll = LatLong.TryParse(szLat, szLon, CultureInfo.InvariantCulture);
                    MFBImageInfo mfbii = await new MFBImageInfo(MFBImageInfoBase.ImageClass.Flight, le.FlightID.ToString(CultureInfo.InvariantCulture)).InitWithFile(mfbpf, txtComment ?? string.Empty, ll);
                    _ = await mfbii.IdempotencyCheck();
                }

                return Content("OK");
            });
        }

        /// <summary>
        /// Scans a photo of an MCDU/FMC/ACARS flight-deck display and returns structured
        /// OOOI flight data (flight number, date, route, OUT/OFF/ON/IN, block/flight time) as
        /// JSON, for pre-filling a pending flight. Gated behind the FlightDeckScan gratuity
        /// since each scan has a real per-call cost (calls a vision-capable LLM).
        /// See MyFlightbook.FlightDeckScan for the extraction/normalization logic and
        /// https://github.com/ericberman/MyFlightbookWeb/issues/1577 for the original spec
        /// and sample images this was built and validated against.
        /// </summary>
        /// <param name="debug">
        /// Admin-only diagnostic mode for tuning (see Playpen/ImageDebug's "?OCR=1" tool):
        /// when true AND the caller is an admin, returns a FlightDeckScanDebugResult (the
        /// normalized ScanResult plus the model's raw, pre-normalization RawExtraction)
        /// instead of the plain ScanResult, so you can tell whether a bad scan came from
        /// the vision model misreading the screen or from a FlightDeckScanNormalizer bug.
        /// Silently ignored for non-admins so this never leaks extra model output to
        /// native-app callers or ordinary donors.
        /// </param>
        [HttpPost]
        public async Task<ActionResult> ScanFlightDeckImage(string txtAuthToken = null, bool debug = false)
        {
            return await SafeOp(async () =>
            {
                string szUser = ProcessForImageUpload(txtAuthToken);

                if (!EarnedGratuity.UserQualifies(szUser, Gratuity.GratuityTypes.FlightDeckScan))
                    throw new UnauthorizedAccessException(Branding.ReBrand(Resources.LocalizedText.errNotAuthorizedFlightDeckScan));

                string key = Request.Files.Keys.Count > 0 ? Request.Files.Keys[0] : null;
                if (key == null)
                    throw new InvalidOperationException(Resources.WebService.errNoImageProvided);

                MFBPostedFile mfbpf = new MFBPostedFile(Request.ImageFile(key));
                byte[] imageBytes = mfbpf.CompatibleContentData();
                if (imageBytes == null || imageBytes.Length == 0)
                    throw new InvalidOperationException(Resources.WebService.errNoImageProvided);

                // CompatibleContentData() returns the original bytes as-is UNLESS the source was
                // HEIC, in which case it's converted to JPEG - so the resulting media type matches
                // the original ContentType except for that one case. Anthropic's API only accepts
                // jpeg/png/gif/webp, so fall back to jpeg for anything else it doesn't recognize.
                string szContentType = (mfbpf.ContentType ?? string.Empty).ToLowerInvariant();
                bool fWasHeic = szContentType.Contains("heic") || szContentType.Contains("heif");
                string mediaType = fWasHeic ? "image/jpeg" : szContentType;
                if (mediaType != "image/jpeg" && mediaType != "image/png" && mediaType != "image/gif" && mediaType != "image/webp")
                    mediaType = "image/jpeg";

                RawExtraction raw = await FlightDeckScanClient.ExtractRawAsync(imageBytes, mediaType);
                ScanResult result = FlightDeckScanNormalizer.BuildResult(raw, DateTime.UtcNow, debug);

                return Content(result.ToJSON(), "application/json");
            });
        }

        [HttpPost]
        public async Task<ActionResult> UploadAircraftImage(string txtAircraft = null, string txtAuthToken = null, string txtComment = null, int id = 0)
        {
            return await SafeOp(async () =>
            {
                string szUser = ProcessForImageUpload(txtAuthToken);

                int idAircraft = Aircraft.idAircraftUnknown;
                bool fUseID = id != 0;
                if (String.IsNullOrEmpty(txtAircraft))
                    throw new MyFlightbookException(Resources.WebService.errBadTailNumber);

                if (fUseID)
                {
                    if (!int.TryParse(txtAircraft, out idAircraft) || idAircraft == Aircraft.idAircraftUnknown)
                        throw new MyFlightbookException(Resources.WebService.errBadTailNumber);
                }
                else if (txtAircraft.Length > Aircraft.maxTailLength || txtAircraft.Length < 3)
                    throw new MyFlightbookException(Resources.WebService.errBadTailNumber);

                UserAircraft ua = new UserAircraft(szUser);
                ua.InvalidateCache();   // in case the aircraft was added but cache is not refreshed.

                Aircraft ac = null;
                if (fUseID)
                {
                    ac = new Aircraft(idAircraft);
                }
                else
                {
                    string szTailNormal = Aircraft.NormalizeTail(txtAircraft);

                    // Look for the aircraft in the list of the user's aircraft (that way you get the right version if it's a multi-version aircraft and no ID was specified
                    // Hack for backwards compatibility with mobile apps and anonymous aircraft
                    // Look to see if the tailnumber matches the anonymous tail 
                    ac = ua.Find(uac =>
                        (String.Compare(Aircraft.NormalizeTail(szTailNormal), Aircraft.NormalizeTail(uac.TailNumber), StringComparison.CurrentCultureIgnoreCase) == 0 ||
                         String.Compare(txtAircraft, uac.HackDisplayTailnumber, StringComparison.CurrentCultureIgnoreCase) == 0));
                }

                if (ac == null || !ua.CheckAircraftForUser(ac))
                    throw new MyFlightbookException(Resources.WebService.errNotYourAirplane);

                foreach (string key in Request.Files.Keys)
                {
                    MFBPostedFile mfbpf = new MFBPostedFile(Request.ImageFile(key));

                    // Check if authorized for videos
                    if (MFBImageInfo.ImageTypeFromFile(mfbpf) == MFBImageInfoBase.ImageFileType.S3VideoMP4 && !EarnedGratuity.UserQualifies(szUser, Gratuity.GratuityTypes.Videos))
                        throw new MyFlightbookException(Branding.ReBrand(Resources.LocalizedText.errNotAuthorizedVideos));

                    MFBImageInfo mfbii = await new MFBImageInfo(MFBImageInfoBase.ImageClass.Aircraft, ac.AircraftID.ToString(CultureInfo.InvariantCulture)).InitWithFile(mfbpf, txtComment ?? string.Empty, null);
                    _ = await mfbii.IdempotencyCheck();
                }

                return Content("OK");
            });
        }

        [HttpPost]
        public async Task<ActionResult> UploadEndorsement(string txtAuthToken = null, string txtComment = null)
        {
            return await SafeOp(async () =>
            {
                string szUser = ProcessForImageUpload(txtAuthToken);

                foreach (string key in Request.Files.Keys)
                {
                    MFBPostedFile mfbpf = new MFBPostedFile(Request.ImageFile(key));

                    MFBImageInfo mfbii = await new MFBImageInfo(MFBImageInfoBase.ImageClass.Endorsement, szUser).InitWithFile(mfbpf, txtComment ?? string.Empty, null);
                    _ = await mfbii.IdempotencyCheck();
                }

                return Content("OK");
            });
        }
        #endregion

        #region AWS SNS Notifications
        [HttpGet]
        [Authorize]
        public ActionResult TestAWSSNSNotify()
        {
            return View("snsListener");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize]
        [ActionName("TestAWSSNSNotify")]
        public ActionResult TestAWSSNSNotifyPost()
        {
            string szAction = Request["btnSubmit"] ?? string.Empty;
            string szJSON = Request["txtTestJSONData"] ?? string.Empty;
            ViewBag.postedJSON = szJSON;
            ViewBag.result = "No errors found";
            try
            {
                switch (szAction)
                {
                    case "Subscribe":
                        SNSUtility.SendTestPost(szJSON, "SubscriptionConfirmation", "~/mvc/Image/AWSSNSListener".ToAbsoluteURL(Request));
                        break;
                    case "Notify":
                        SNSUtility.SendTestPost(JsonConvert.SerializeObject(new SNSNotification() { Message = szJSON }), "Notification", "~/mvc/Image/AWSSNSListener".ToAbsoluteURL(Request));
                        break;
                    default:
                        throw new InvalidOperationException($"Unknown action '{szAction}'");
                }
            }
            catch (InvalidOperationException ex)
            {
                ViewBag.result = ex.Message;
            }
            return View("snsListener");
        }

        [HttpPost]
        public async Task<ActionResult> AWSSNSListener()
        {
            _  = await SNSUtility.ProcessAWSSNSMessage(Request.InputStream, Request.Headers["x-amz-sns-message-type"]);
            return Content("OK");
        }
        #endregion

        #region displaying of images
        [ChildActionOnly]
        public ActionResult ImageListDisplay(ImageList il, string altText = "", bool fCanDelete = false, bool fCanEdit = false, bool fCanMakeDefault = false, GeoLinkType zoomLinkType = GeoLinkType.None, string confirmText = "", string defaultImage = "", string onMakeDefault = "", string onDelete = "", string onAnnotate = "", IDictionary<string, ImageScanStatus> scanStatus = null)
        {
            if (il == null)
                throw new ArgumentNullException(nameof(il));
            ViewBag.rgmfbii = il.ImageArray;
            ViewBag.altText = altText;
            ViewBag.fCanDelete = fCanDelete;
            ViewBag.fCanEdit = fCanEdit;
            ViewBag.fCanMakeDefault = fCanMakeDefault;
            ViewBag.zoomLinkType = zoomLinkType;
            ViewBag.confirmText = confirmText;
            ViewBag.defaultImage = defaultImage;
            ViewBag.onDelete = onDelete;
            ViewBag.onAnnotate = onAnnotate;
            ViewBag.onMakeDefault = onMakeDefault;
            ViewBag.scanStatus = scanStatus;

            return PartialView("_imageList");
        }

        [ChildActionOnly]
        public ActionResult EditableImage(MFBImageInfoBase mfbii, string altText = "", bool fCanDelete = false, bool fCanEdit = false, bool fCanMakeDefault = false, GeoLinkType zoomLinkType = GeoLinkType.None, bool fIsDefault = false, string confirmText = "", string onMakeDefault = "", string onDelete = "", string onAnnotate = "", IDictionary<string, ImageScanStatus> scanStatus = null)
        {
            ViewBag.mfbii = mfbii;
            ViewBag.scanStatus = scanStatus;

            ViewBag.altText = altText;
            ViewBag.fCanDelete = fCanDelete;
            ViewBag.fCanEdit = fCanEdit;
            ViewBag.fCanMakeDefault = fCanMakeDefault;
            ViewBag.zoomLinkType = zoomLinkType;
            ViewBag.fIsDefault = fIsDefault;
            ViewBag.confirmText = confirmText;
            ViewBag.onDelete = onDelete;
            ViewBag.onAnnotate = onAnnotate;
            ViewBag.onMakeDefault = onMakeDefault;
            return PartialView("_editableImage");
        }

        [ChildActionOnly]
        public ActionResult HoverImageList(IEnumerable<MFBImageInfo> rgmfbii, string imageClasses = null)
        {
            ViewBag.images = rgmfbii;
            ViewBag.imageClasses = imageClasses;
            return PartialView("_hoverImageList");
        }

        [Authorize]
        public ActionResult PendingImage(string id, int full = 0)
        {
            string szKey = id;
            MFBPendingImage mfbpb;
            if (!String.IsNullOrEmpty(szKey) && ((mfbpb = (MFBPendingImage)Session[szKey]) != null))
            {
                if (mfbpb.ImageType == MFBImageInfoBase.ImageFileType.PDF)
                    return File(mfbpb.PostedFile.TempFileName, "application/pdf");
                else if (mfbpb.ImageType == MFBImageInfoBase.ImageFileType.JPEG)
                {
                    try
                    {
                        return File(full != 0 ? mfbpb.PostedFile.CompatibleContentData() : mfbpb.PostedFile.ThumbnailBytes(), "image/jpeg");
                    }
                    catch (ImageMagick.MagickException) { }   // e.g., format blocked by security policy or corrupt image - fall through to placeholder
                }
            }
            return Redirect("~/Images/x.gif");
        }

        [Authorize]
        public ActionResult ViewUser(string id)
        {
            string szUser = id;

            if (!String.IsNullOrEmpty(szUser) && User.Identity.IsAuthenticated)
            {
                // Two scenarios where we're allowed to see the image:
                // (a) we're the user or 
                // (b) we are both in the same club.
                // ClubMember.ShareClub returns true for both of these.
                if (ClubMember.CheckUsersShareClub(User.Identity.Name, szUser, true, false))
                {
                    Profile pf = MyFlightbook.Profile.GetUser(szUser);
                    if (pf.HasHeadShot)
                        return File(pf.HeadShot.ToArray(), "image/jpeg");
                }
            }
            return File("~/Public/tabimages/ProfileTab.png".MapAbsoluteFilePath(), "image/png");
        }

        public ActionResult ViewUserWithKey(string id, string key)
        {
            if (String.IsNullOrEmpty(id))
                throw new ArgumentNullException(nameof(id));
            if (String.IsNullOrEmpty(key))
                throw new ArgumentNullException(nameof(key));

            long utcNow = DateTime.UtcNow.Ticks;
            bool fKey = (long.TryParse(new Encryptors.SharedDataEncryptor().Decrypt(key ?? string.Empty), out long ticks) && utcNow - ticks > 0 && TimeSpan.FromTicks(utcNow - ticks).TotalMinutes < 5);

            Profile pf = MyFlightbook.Profile.GetUser(id);
            return fKey && pf.HasHeadShot ? (ActionResult)File(pf.HeadShot.ToArray(), "image/jpeg") : File("~/Public/tabimages/ProfileTab.png".MapAbsoluteFilePath(), "image/png");
        }

        #endregion

        // GET: mvc/Image
        public ActionResult Index()
        {
            // Should never call this directly.
            return HttpNotFound();
        }
    }
}