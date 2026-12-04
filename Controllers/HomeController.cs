using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoresManagementSystem.Models;

namespace StoresManagementSystem.Controllers
{
    [Authorize]
    public class HomeController : Controller
    {
        private readonly ILogger<HomeController> _logger;
        private readonly string _cs;

        public HomeController(ILogger<HomeController> logger, IConfiguration config)
        {
            _logger = logger;
            _cs = config.GetConnectionString("DefaultConnection");
        }

        public IActionResult Index()
        {
            // âœ… ADD: Validate server-side session matches cookie session
            var cookieSessionId = User.FindFirst("SessionId")?.Value;
            var serverSessionId = HttpContext.Session.GetString("AuthSessionId");

            if (!string.IsNullOrEmpty(cookieSessionId) && cookieSessionId != serverSessionId)
            {
                // Session mismatch â€” force re-login
                _logger.LogWarning("Session mismatch for user {UserId}. Forcing logout.", User.Identity?.Name);
                HttpContext.Session.Clear();
                return RedirectToAction("Index", "Login");
            }

            return View();
        }

        // ------------------------------------------------------------------
        // GET: Home/Kpis - the live numbers behind the Home KPI cards, for the
        // logged-in user's factory (all factories if the user has none).
        // Fabric + Accessories together, same per-barcode rules as Inventory
        // Status / Stock Taking:
        //   Fabric balance      = QtyMTS - IssueQty + ReturnQty
        //   Accessories balance = (UpdateQty if > 0 or split parent, else Qty) - IssuQty
        //   Factory             = Location.FactoryCode, else the invoice's factory
        //   Hold / Reject       = the Location's Rack is named "Hold" / "Reject"
        //   Age                 = days since invoice date
        // Split children are live stock but are never counted as "received".
        // ------------------------------------------------------------------
        [HttpGet]
        public IActionResult Kpis()
        {
            var factory = User.FindFirst("FactoryCode")?.Value;

            const string sql = @"
SET NOCOUNT ON;
DECLARE @Today DATE = CAST(GETDATE() AS DATE);
DECLARE @From30 DATE = DATEADD(DAY, -29, @Today);
DECLARE @From60 DATE = DATEADD(DAY, -59, @Today);

SELECT * INTO #inv FROM (
    SELECT CAST('F' AS CHAR(1)) AS Mat,
           ISNULL(NULLIF(loc.FactoryCode, ''), i.FactoryCode) AS Factory,
           NULLIF(LTRIM(RTRIM(iid.LocationRefNo)), '') AS LocRef,
           LTRIM(RTRIM(ISNULL(loc.RackName, ''))) AS Rack,
           CAST(ISNULL(iid.QtyMTS, 0)
                - ISNULL(TRY_CONVERT(DECIMAL(18,2), REPLACE(iid.IssueQty, ',', '')), 0)
                + ISNULL(TRY_CONVERT(DECIMAL(18,2), REPLACE(iid.ReturnQty, ',', '')), 0) AS DECIMAL(18,2)) AS Balance,
           CAST(iid.CreatedAt AS DATETIME) AS ReceivedOn,
           CAST(ISNULL(i.InvoiceDate, iid.CreatedAt) AS DATETIME) AS AgeFrom,
           CASE WHEN iid.Status = 'Split' OR iid.Comment LIKE 'Split from parent roll %' THEN 1 ELSE 0 END AS IsChild
    FROM InvoiceItemDetails iid
    LEFT JOIN InvoiceDetails i ON i.InvoiceID = iid.InvoiceID
    OUTER APPLY (SELECT TOP 1 l.FactoryCode, l.RackName FROM Location l
                 WHERE l.SequenceNumber = iid.LocationRefNo AND ISNULL(l.IsDeleted, 0) = 0) loc
    WHERE ISNULL(iid.SequenceNumber, '') <> ''
    UNION ALL
    SELECT 'A',
           ISNULL(NULLIF(loc.FactoryCode, ''), h.FactoryCode),
           NULLIF(LTRIM(RTRIM(d.LocationRefNo)), ''),
           LTRIM(RTRIM(ISNULL(loc.RackName, ''))),
           CAST(CASE WHEN ISNULL(TRY_CONVERT(DECIMAL(18,2), REPLACE(d.UpdateQty, ',', '')), 0) > 0
                       OR ISNULL(d.NoCount, 0) > 0
                     THEN ISNULL(TRY_CONVERT(DECIMAL(18,2), REPLACE(d.UpdateQty, ',', '')), 0)
                     ELSE ISNULL(d.Qty, 0) END
                - ISNULL(TRY_CONVERT(DECIMAL(18,2), REPLACE(d.IssuQty, ',', '')), 0) AS DECIMAL(18,2)),
           CAST(ISNULL(h.CreatedOn, h.InvoiceDate) AS DATETIME),
           CAST(h.InvoiceDate AS DATETIME),
           CASE WHEN d.SequenceNumber LIKE '%-%' THEN 1 ELSE 0 END
    FROM AccessoriesDetails d
    LEFT JOIN AccessoriesHeaders h ON h.Id = d.HeaderId
    OUTER APPLY (SELECT TOP 1 l.FactoryCode, l.RackName FROM Location l
                 WHERE l.SequenceNumber = d.LocationRefNo AND ISNULL(l.IsDeleted, 0) = 0) loc
    WHERE ISNULL(d.SequenceNumber, '') <> ''
) x
WHERE @Factory IS NULL OR x.Factory = @Factory;

SELECT
    SUM(CASE WHEN Mat = 'F' AND Balance > 0 THEN 1 ELSE 0 END) AS LiveFabric,
    SUM(CASE WHEN Mat = 'A' AND Balance > 0 THEN 1 ELSE 0 END) AS LiveAcc,
    SUM(CASE WHEN Mat = 'F' AND Balance > 0 THEN Balance ELSE 0 END) AS FabricMeters,
    SUM(CASE WHEN Balance > 0 AND LocRef IS NULL THEN 1 ELSE 0 END) AS NotStored,
    MAX(CASE WHEN Balance > 0 AND LocRef IS NULL THEN DATEDIFF(DAY, ReceivedOn, GETDATE()) END) AS NotStoredOldestDays,
    SUM(CASE WHEN Balance > 0 AND Rack = 'Hold' THEN 1 ELSE 0 END) AS Hold,
    SUM(CASE WHEN Balance > 0 AND Rack = 'Reject' THEN 1 ELSE 0 END) AS Reject,
    SUM(CASE WHEN Balance > 0 AND DATEDIFF(DAY, AgeFrom, GETDATE()) > 90 THEN 1 ELSE 0 END) AS Aged90,
    SUM(CASE WHEN Balance > 0 AND DATEDIFF(DAY, AgeFrom, GETDATE()) > 180 THEN 1 ELSE 0 END) AS Aged180,
    COUNT(DISTINCT CASE WHEN Balance > 0 THEN LocRef END) AS UsedLocations,
    SUM(CASE WHEN IsChild = 0 AND ReceivedOn >= @From30 THEN 1 ELSE 0 END) AS Received30,
    SUM(CASE WHEN IsChild = 0 AND ReceivedOn >= @From60 AND ReceivedOn < @From30 THEN 1 ELSE 0 END) AS ReceivedPrev30
FROM #inv;

SELECT SUM(CASE WHEN Day >= @From30 THEN 1 ELSE 0 END) AS Issued30,
       SUM(CASE WHEN Day < @From30 THEN 1 ELSE 0 END) AS IssuedPrev30
FROM (
    SELECT CAST(ISNULL(d.CreatedDate, i.CreatedDate) AS DATE) AS Day
    FROM IssuingDetails d INNER JOIN Issuing i ON i.Id = d.IssuingId
    WHERE (@Factory IS NULL OR i.FromFactoryCode = @Factory) AND ISNULL(d.CreatedDate, i.CreatedDate) >= @From60
    UNION ALL
    SELECT CAST(h.CreatedDate AS DATE)
    FROM AccessoriesIssuingDetails d INNER JOIN AccessoriesIssuingHeaders h ON h.Id = d.HeaderId
    WHERE (@Factory IS NULL OR h.FactoryCode = @Factory) AND h.CreatedDate >= @From60
) o;

SELECT COUNT(*) AS ActiveLocations FROM Location
WHERE ISNULL(IsDeleted, 0) = 0 AND ActiveStatus = 1 AND (@Factory IS NULL OR FactoryCode = @Factory);

IF OBJECT_ID('dbo.StockTakeSessions', 'U') IS NOT NULL
    SELECT SUM(CASE WHEN Status IN ('InProgress', 'Paused') THEN 1 ELSE 0 END) AS OpenTakes, MAX(CompletedOn) AS LastCompleted
    FROM StockTakeSessions WHERE @Factory IS NULL OR FactoryCode = @Factory;
ELSE
    SELECT CAST(0 AS INT) AS OpenTakes, CAST(NULL AS DATETIME) AS LastCompleted;
";

            try
            {
                using var con = new Microsoft.Data.SqlClient.SqlConnection(_cs);
                con.Open();
                using var cmd = new Microsoft.Data.SqlClient.SqlCommand(sql, con) { CommandTimeout = 120 };
                cmd.Parameters.Add("@Factory", System.Data.SqlDbType.NVarChar, 50).Value =
                    string.IsNullOrEmpty(factory) ? DBNull.Value : factory;
                using var rd = cmd.ExecuteReader();

                int I(object v) => v == DBNull.Value || v == null ? 0 : Convert.ToInt32(v);

                rd.Read();
                var stock = new
                {
                    liveFabric = I(rd["LiveFabric"]),
                    liveAcc = I(rd["LiveAcc"]),
                    fabricMeters = rd["FabricMeters"] == DBNull.Value ? 0m : Convert.ToDecimal(rd["FabricMeters"]),
                    notStored = I(rd["NotStored"]),
                    notStoredOldestDays = rd["NotStoredOldestDays"] == DBNull.Value ? (int?)null : I(rd["NotStoredOldestDays"]),
                    hold = I(rd["Hold"]),
                    reject = I(rd["Reject"]),
                    aged90 = I(rd["Aged90"]),
                    aged180 = I(rd["Aged180"]),
                    usedLocations = I(rd["UsedLocations"]),
                    received30 = I(rd["Received30"]),
                    receivedPrev30 = I(rd["ReceivedPrev30"])
                };
                rd.NextResult(); rd.Read();
                var issued30 = I(rd["Issued30"]);
                var issuedPrev30 = I(rd["IssuedPrev30"]);
                rd.NextResult(); rd.Read();
                var activeLocations = I(rd["ActiveLocations"]);
                rd.NextResult(); rd.Read();
                var openTakes = I(rd["OpenTakes"]);
                var lastStockTake = rd["LastCompleted"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(rd["LastCompleted"]);

                return Json(new { success = true, factory, stock, issued30, issuedPrev30, activeLocations, openTakes, lastStockTake });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Home KPIs failed");
                return Json(new { success = false, message = "Could not load the KPI figures." });
            }
        }

        public IActionResult Privacy()
        {
            return View();
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }
    }
}
