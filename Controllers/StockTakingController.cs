using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using OfficeOpenXml;
using OfficeOpenXml.Style;

namespace StoresManagementSystem.Controllers
{
    // Operations -> Stock Taking (Fabric / Accessories).
    //
    // A stock take is a session (StockTakeSessions) for one factory + material
    // type. It can be Paused and Resumed any number of times (e.g. carried over
    // to the next day) and is finally Completed. Every change is logged to
    // StockTakeSessionLog.
    //
    // Counting (StockTakeEntries) - one barcode box:
    //   - Scan   : scanned barcode -> added automatically.
    //   - Manual : barcode typed in by hand (label won't scan) -> added with
    //              the Add button.
    //   Both go straight into the count (no temporary list / confirmation).
    //
    // Issuing that happens while the stock take is open is tracked (issues from
    // this factory between StartedOn and CompletedOn/now). A barcode counted
    // BEFORE it was issued has its issued qty taken off the count, since that
    // stock has since left the store.
    //
    // System Qty per barcode uses the same balance rules as the Location Scan /
    // Inventory Status screens:
    //   Fabric      : QtyMTS - IssueQty + ReturnQty
    //   Accessories : (UpdateQty if > 0 or split parent, else Qty) - IssuQty
    // Split children carry their own qty and the parent is reduced on split, so
    // summing every barcode's balance gives the physical stock.
    [Authorize]
    public class StockTakingController : Controller
    {
        private readonly string _cs;

        public StockTakingController(IConfiguration config)
        {
            _cs = config.GetConnectionString("DefaultConnection");
        }

        private string CurrentUser => User.Identity?.Name ?? "System";

        private static string NormType(string type) =>
            string.Equals((type ?? "").Trim(), "fabric", StringComparison.OrdinalIgnoreCase) ? "Fabric" : "Accessories";

        private static string Key(string s) => (s ?? "").Trim().ToUpperInvariant();

        public IActionResult Index(string type)
        {
            ViewBag.MaterialType = NormType(type);
            ViewBag.UserFactoryCode = User.FindFirst("FactoryCode")?.Value ?? "";
            return View();
        }

        // ------------------------------------------------------------------
        // Sessions
        // ------------------------------------------------------------------

        [HttpGet]
        public IActionResult Factories()
        {
            var list = new List<object>();
            using var con = Open();
            using var cmd = new SqlCommand(
                "SELECT FactoryCode, FactoryName FROM Factory WHERE ISNULL(IsDeleted, 0) = 0 ORDER BY FactoryCode;", con);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
                list.Add(new { factoryCode = rd["FactoryCode"] as string, factoryName = rd["FactoryName"] as string });
            return Json(list);
        }

        [HttpGet]
        public IActionResult Sessions(string type, string factoryCode)
        {
            var mt = NormType(type);
            var list = new List<object>();
            using var con = Open();
            using var cmd = new SqlCommand(@"
                SELECT TOP 100 s.Id, s.StockTakeNo, s.FactoryCode, s.Status, s.StartedOn, s.StartedBy,
                       s.CompletedOn, s.Remarks,
                       (SELECT COUNT(*) FROM StockTakeEntries e WHERE e.SessionId = s.Id AND e.EntryStatus = 'Confirmed') AS Counted
                FROM StockTakeSessions s
                WHERE s.MaterialType = @Type AND (@Factory = '' OR s.FactoryCode = @Factory)
                ORDER BY CASE WHEN s.Status = 'Completed' THEN 1 ELSE 0 END, s.Id DESC;", con);
            cmd.Parameters.AddWithValue("@Type", mt);
            cmd.Parameters.AddWithValue("@Factory", (factoryCode ?? "").Trim());
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                list.Add(new
                {
                    id = (int)rd["Id"],
                    stockTakeNo = rd["StockTakeNo"] as string,
                    factoryCode = rd["FactoryCode"] as string,
                    status = rd["Status"] as string,
                    startedOn = (DateTime)rd["StartedOn"],
                    startedBy = rd["StartedBy"] as string,
                    completedOn = rd["CompletedOn"] as DateTime?,
                    remarks = rd["Remarks"] as string,
                    counted = (int)rd["Counted"]
                });
            }
            return Json(list);
        }

        // History tab: completed stock takes, filterable by completed date and
        // Stock Take No / remarks, so old counts can be found, viewed and
        // re-downloaded. Paged server-side, 10 per page (OFFSET/FETCH).
        private const int HistoryPageSize = 10;

        [HttpGet]
        public IActionResult History(string type, string factoryCode, DateTime? from, DateTime? to, string q, int page = 1)
        {
            if (page < 1) page = 1;
            var list = new List<object>();
            var total = 0;
            using var con = Open();
            using var cmd = new SqlCommand(@"
                SELECT s.Id, s.StockTakeNo, s.FactoryCode, s.Remarks, s.StartedOn, s.StartedBy,
                       COUNT(*) OVER () AS TotalRows,
                       s.CompletedOn, s.CompletedBy,
                       ISNULL(e.Counted, 0) AS Counted, ISNULL(e.Scanned, 0) AS Scanned,
                       ISNULL(e.Manual, 0) AS Manual, ISNULL(e.TotalQty, 0) AS TotalQty,
                       (SELECT COUNT(*) FROM StockTakeSessionLog l WHERE l.SessionId = s.Id AND l.Action = 'Pause') AS Pauses
                FROM StockTakeSessions s
                OUTER APPLY (SELECT COUNT(*) AS Counted,
                                    SUM(CASE WHEN x.EntryMode = 'Scan' THEN 1 ELSE 0 END) AS Scanned,
                                    SUM(CASE WHEN x.EntryMode = 'Manual' THEN 1 ELSE 0 END) AS Manual,
                                    SUM(x.CountedQty) AS TotalQty
                             FROM StockTakeEntries x
                             WHERE x.SessionId = s.Id AND x.EntryStatus = 'Confirmed') e
                WHERE s.MaterialType = @Type AND s.Status = 'Completed'
                  AND (@Factory = '' OR s.FactoryCode = @Factory)
                  AND (@From IS NULL OR s.CompletedOn >= @From)
                  AND (@To IS NULL OR s.CompletedOn < DATEADD(DAY, 1, @To))
                  AND (@Q = '' OR s.StockTakeNo LIKE '%' + @Q + '%' OR s.Remarks LIKE '%' + @Q + '%')
                ORDER BY s.CompletedOn DESC, s.Id DESC
                OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY;", con);
            cmd.Parameters.AddWithValue("@Skip", (page - 1) * HistoryPageSize);
            cmd.Parameters.AddWithValue("@Take", HistoryPageSize);
            cmd.Parameters.AddWithValue("@Type", NormType(type));
            cmd.Parameters.AddWithValue("@Factory", (factoryCode ?? "").Trim());
            cmd.Parameters.Add("@From", System.Data.SqlDbType.Date).Value = (object)from?.Date ?? DBNull.Value;
            cmd.Parameters.Add("@To", System.Data.SqlDbType.Date).Value = (object)to?.Date ?? DBNull.Value;
            cmd.Parameters.AddWithValue("@Q", (q ?? "").Trim());
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                total = (int)rd["TotalRows"];
                list.Add(new
                {
                    id = (int)rd["Id"],
                    stockTakeNo = rd["StockTakeNo"] as string,
                    factoryCode = rd["FactoryCode"] as string,
                    remarks = rd["Remarks"] as string,
                    startedOn = (DateTime)rd["StartedOn"],
                    startedBy = rd["StartedBy"] as string,
                    completedOn = rd["CompletedOn"] as DateTime?,
                    completedBy = rd["CompletedBy"] as string,
                    counted = (int)rd["Counted"],
                    scanned = (int)rd["Scanned"],
                    manual = (int)rd["Manual"],
                    totalQty = (decimal)rd["TotalQty"],
                    pauses = (int)rd["Pauses"]
                });
            }
            return Json(new { rows = list, total, page, pageSize = HistoryPageSize });
        }

        [HttpPost]
        public IActionResult StartSession(string type, string factoryCode, string remarks)
        {
            var mt = NormType(type);
            factoryCode = (factoryCode ?? "").Trim();
            if (factoryCode.Length == 0)
                return Json(new { success = false, message = "Select a factory." });

            using var con = Open();
            using var tx = con.BeginTransaction();

            // Only one open (In Progress / Paused) stock take per factory + type -
            // two parallel counts of the same store would double-count.
            using (var cmd = new SqlCommand(@"
                SELECT TOP 1 Id, StockTakeNo FROM StockTakeSessions WITH (UPDLOCK, HOLDLOCK)
                WHERE MaterialType = @Type AND FactoryCode = @Factory AND Status <> 'Completed';", con, tx))
            {
                cmd.Parameters.AddWithValue("@Type", mt);
                cmd.Parameters.AddWithValue("@Factory", factoryCode);
                using var rd = cmd.ExecuteReader();
                if (rd.Read())
                {
                    var openNo = rd["StockTakeNo"] as string;
                    var openId = (int)rd["Id"];
                    rd.Close();
                    tx.Rollback();
                    return Json(new { success = false, existingId = openId,
                        message = $"Stock take {openNo} is still open for {factoryCode}. Resume it or complete it first." });
                }
            }

            var prefix = mt == "Fabric" ? "STF" : "STA";
            int next;
            using (var cmd = new SqlCommand(@"
                SELECT ISNULL(MAX(TRY_CONVERT(INT, SUBSTRING(StockTakeNo, 4, 20))), 0) + 1
                FROM StockTakeSessions WITH (UPDLOCK, HOLDLOCK)
                WHERE StockTakeNo LIKE @Prefix + '%';", con, tx))
            {
                cmd.Parameters.AddWithValue("@Prefix", prefix);
                next = Convert.ToInt32(cmd.ExecuteScalar());
            }
            var no = prefix + next.ToString("D5");

            int id;
            using (var cmd = new SqlCommand(@"
                INSERT INTO StockTakeSessions (StockTakeNo, MaterialType, FactoryCode, Remarks, Status, StartedOn, StartedBy, LastActionOn)
                VALUES (@No, @Type, @Factory, @Remarks, 'InProgress', GETDATE(), @User, GETDATE());
                SELECT CAST(SCOPE_IDENTITY() AS INT);", con, tx))
            {
                cmd.Parameters.AddWithValue("@No", no);
                cmd.Parameters.AddWithValue("@Type", mt);
                cmd.Parameters.AddWithValue("@Factory", factoryCode);
                cmd.Parameters.AddWithValue("@Remarks", (object)NullIfBlank(remarks) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@User", CurrentUser);
                id = (int)cmd.ExecuteScalar();
            }
            Log(con, tx, id, "Start", remarks);
            tx.Commit();

            return Json(new { success = true, id, stockTakeNo = no, message = $"Stock take {no} started." });
        }

        [HttpPost]
        public IActionResult Pause(int id, string note) => ChangeStatus(id, "InProgress", "Paused", "Pause", note);

        [HttpPost]
        public IActionResult Resume(int id, string note) => ChangeStatus(id, "Paused", "InProgress", "Resume", note);

        [HttpPost]
        public IActionResult Complete(int id, string note)
        {
            using var con = Open();
            var s = GetSession(con, null, id);
            if (s == null) return Json(new { success = false, message = "Stock take not found." });
            if (s.Status == "Completed") return Json(new { success = false, message = "Already completed." });

            using var tx = con.BeginTransaction();
            using (var cmd = new SqlCommand(@"
                UPDATE StockTakeSessions
                SET Status = 'Completed', CompletedOn = GETDATE(), CompletedBy = @User, LastActionOn = GETDATE()
                WHERE Id = @Id AND Status <> 'Completed';", con, tx))
            {
                cmd.Parameters.AddWithValue("@Id", id);
                cmd.Parameters.AddWithValue("@User", CurrentUser);
                if (cmd.ExecuteNonQuery() == 0)
                {
                    tx.Rollback();
                    return Json(new { success = false, message = "Already completed." });
                }
            }

            // Freeze the system balance as it stands at completion.
            using (var cmd = new SqlCommand($@"
                INSERT INTO StockTakeSystemSnapshot (SessionId, Barcode, ItemCode, ItemName, UOM, LocationRefNo, Balance)
                SELECT @Id, inv.Barcode, inv.ItemCode, inv.ItemName, inv.UOM, inv.LocationRefNo, inv.Balance
                FROM ({InventorySql(s.MaterialType)}) inv
                WHERE inv.FactoryCode = @Factory AND inv.Balance > 0;", con, tx))
            {
                cmd.CommandTimeout = 120;
                cmd.Parameters.AddWithValue("@Id", id);
                cmd.Parameters.AddWithValue("@Factory", s.FactoryCode);
                cmd.ExecuteNonQuery();
            }
            Log(con, tx, id, "Complete", note);
            tx.Commit();

            return Json(new { success = true, message = $"Stock take {s.StockTakeNo} completed." });
        }

        private IActionResult ChangeStatus(int id, string from, string to, string action, string note)
        {
            using var con = Open();
            using var tx = con.BeginTransaction();
            using (var cmd = new SqlCommand(@"
                UPDATE StockTakeSessions SET Status = @To, LastActionOn = GETDATE()
                WHERE Id = @Id AND Status = @From;", con, tx))
            {
                cmd.Parameters.AddWithValue("@Id", id);
                cmd.Parameters.AddWithValue("@From", from);
                cmd.Parameters.AddWithValue("@To", to);
                if (cmd.ExecuteNonQuery() == 0)
                {
                    tx.Rollback();
                    var s = GetSession(con, null, id);
                    return Json(new { success = false,
                        message = s == null ? "Stock take not found." : $"Can't {action.ToLower()} - stock take is {StatusText(s.Status)}." });
                }
            }
            Log(con, tx, id, action, note);
            tx.Commit();
            return Json(new { success = true, message = action == "Pause" ? "Stock take paused." : "Stock take resumed." });
        }

        [HttpGet]
        public IActionResult SessionDetail(int id)
        {
            using var con = Open();
            var s = GetSession(con, null, id);
            if (s == null) return Json(new { success = false, message = "Stock take not found." });

            var locations = LoadLocations(con);
            var entries = LoadEntries(con, id).Select(e => new
            {
                id = e.Id,
                barcode = e.Barcode,
                entryMode = e.EntryMode,
                entryStatus = e.EntryStatus,
                itemCode = e.ItemCode,
                itemName = e.ItemName,
                uom = e.UOM,
                locationRefNo = e.LocationRefNo,
                location = FindLocation(locations, e.LocationRefNo),
                systemQty = e.SystemQty,
                countedQty = e.CountedQty,
                inSystem = e.InSystem,
                remarks = e.Remarks,
                createdOn = e.CreatedOn,
                createdBy = e.CreatedBy,
                confirmedOn = e.ConfirmedOn,
                confirmedBy = e.ConfirmedBy
            }).ToList();

            var log = new List<object>();
            using (var cmd = new SqlCommand(
                "SELECT Action, ActionOn, ActionBy, Note FROM StockTakeSessionLog WHERE SessionId = @Id ORDER BY Id;", con))
            {
                cmd.Parameters.AddWithValue("@Id", id);
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                    log.Add(new { action = rd["Action"] as string, actionOn = (DateTime)rd["ActionOn"],
                                  actionBy = rd["ActionBy"] as string, note = rd["Note"] as string });
            }

            return Json(new
            {
                success = true,
                session = new
                {
                    id = s.Id, stockTakeNo = s.StockTakeNo, materialType = s.MaterialType, factoryCode = s.FactoryCode,
                    status = s.Status, remarks = s.Remarks, startedOn = s.StartedOn, startedBy = s.StartedBy,
                    completedOn = s.CompletedOn, completedBy = s.CompletedBy
                },
                entries,
                log
            });
        }

        // ------------------------------------------------------------------
        // Counting
        // ------------------------------------------------------------------

        // One barcode box for both. The page tells scanned from typed input by
        // typing speed and sends mode = "Scan" or "Manual":
        // Both are counted straight away; the mode is only recorded. Either way the barcode must exist, and Stock Qty is the Ref No's
        // Balance Qty - the same figure the Inventory Status Item Code-wise
        // Detail View shows for that Ref No. It is not typed in.
        [HttpPost]
        public IActionResult AddScan(int sessionId, string barcode, string mode, string remarks)
        {
            barcode = (barcode ?? "").Trim();
            if (barcode.Length == 0) return Json(new { success = false, message = "Scan or type a barcode." });
            var manual = string.Equals(mode, "Manual", StringComparison.OrdinalIgnoreCase);

            using var con = Open();
            var s = GetSession(con, null, sessionId);
            var err = CheckOpen(s);
            if (err != null) return Json(new { success = false, message = err });

            var dup = FindDuplicate(con, sessionId, barcode, null);
            if (dup != null) return Json(new { success = false, duplicate = true, message = dup });

            var item = LookupBarcode(con, s.MaterialType, barcode);
            if (item == null)
                return Json(new { success = false, notFound = true,
                    message = $"Barcode '{barcode}' is not in the system. Check the Ref No." });

            var warnings = new List<string>();
            if (!string.Equals(Key(item.FactoryCode), Key(s.FactoryCode)))
                warnings.Add($"system shows this barcode at factory {item.FactoryCode ?? "-"}");
            if (item.Balance <= 0)
                warnings.Add("system shows it as fully issued (balance 0)");

            var qty = Math.Max(item.Balance, 0);
            var id = InsertEntry(con, sessionId, barcode, manual ? "Manual" : "Scan", "Confirmed",
                item.ItemCode, item.ItemName, item.UOM, item.LocationRefNo, item.Balance, qty, true, remarks, confirmed: true);

            return Json(new
            {
                success = true,
                id,
                message = $"{barcode} counted - {item.ItemCode} qty {qty:0.##}",
                warning = warnings.Count > 0 ? $"{barcode}: " + string.Join("; ", warnings) + "." : null
            });
        }

        [HttpPost]
        public IActionResult UpdateEntry(int sessionId, int id, decimal countedQty, string locationRefNo, string remarks)
        {
            if (countedQty < 0) return Json(new { success = false, message = "Qty can't be negative." });
            using var con = Open();
            var err = CheckOpen(GetSession(con, null, sessionId));
            if (err != null) return Json(new { success = false, message = err });

            using var cmd = new SqlCommand(@"
                UPDATE StockTakeEntries
                SET CountedQty = CASE WHEN InSystem = 1 THEN CountedQty ELSE @Qty END,  -- system Balance Qty, not editable
                    LocationRefNo = @Loc, Remarks = @Remarks
                WHERE Id = @Id AND SessionId = @Session;", con);
            cmd.Parameters.AddWithValue("@Qty", countedQty);
            cmd.Parameters.AddWithValue("@Loc", (object)NullIfBlank(locationRefNo) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Remarks", (object)NullIfBlank(remarks) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Id", id);
            cmd.Parameters.AddWithValue("@Session", sessionId);
            return cmd.ExecuteNonQuery() > 0
                ? Json(new { success = true, message = "Entry updated." })
                : Json(new { success = false, message = "Entry not found." });
        }

        [HttpPost]
        public IActionResult DeleteEntry(int sessionId, int id)
        {
            using var con = Open();
            var err = CheckOpen(GetSession(con, null, sessionId));
            if (err != null) return Json(new { success = false, message = err });

            using var cmd = new SqlCommand("DELETE FROM StockTakeEntries WHERE Id = @Id AND SessionId = @Session;", con);
            cmd.Parameters.AddWithValue("@Id", id);
            cmd.Parameters.AddWithValue("@Session", sessionId);
            return cmd.ExecuteNonQuery() > 0
                ? Json(new { success = true, message = "Entry removed." })
                : Json(new { success = false, message = "Entry not found." });
        }

        // ------------------------------------------------------------------
        // Issuing during the stock take
        // ------------------------------------------------------------------

        [HttpGet]
        public IActionResult IssuingTracking(int sessionId)
        {
            using var con = Open();
            var s = GetSession(con, null, sessionId);
            if (s == null) return Json(new { success = false, message = "Stock take not found." });

            var issues = LoadIssues(con, s);
            var entries = LoadEntries(con, sessionId);
            ApplyCountTiming(issues, entries);

            return Json(new
            {
                success = true,
                from = s.StartedOn,
                to = s.CompletedOn,
                totalQty = issues.Sum(i => i.Qty),
                adjustQty = issues.Sum(i => i.AdjustQty),
                rows = issues.Select(i => new
                {
                    barcode = i.Barcode, itemCode = i.ItemCode, itemName = i.ItemName, qty = i.Qty,
                    issuedOn = i.IssuedOn, issuedBy = i.IssuedBy, refNo = i.RefNo, issueType = i.IssueType,
                    toFactory = i.ToFactory, countState = i.CountState, countedOn = i.CountedOn, adjustQty = i.AdjustQty
                })
            });
        }

        // ------------------------------------------------------------------
        // Item-wise inventory (system vs scanned vs manual)
        // ------------------------------------------------------------------

        [HttpGet]
        public IActionResult ItemWise(int sessionId)
        {
            using var con = Open();
            var s = GetSession(con, null, sessionId);
            if (s == null) return Json(new { success = false, message = "Stock take not found." });
            var rows = BuildItemWise(con, s, out _, out _, out _);
            return Json(new { success = true, snapshot = s.Status == "Completed", rows });
        }

        [HttpGet]
        public IActionResult ExportExcel(int sessionId)
        {
            using var con = Open();
            var s = GetSession(con, null, sessionId);
            if (s == null) return NotFound();

            var rows = BuildItemWise(con, s, out var system, out var entries, out var issues);

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
            using var package = new ExcelPackage();

            // --- Item-wise summary
            var ws = package.Workbook.Worksheets.Add("Item-wise Summary");
            ws.Cells[1, 1].Value = $"Stock Taking {s.StockTakeNo} - {s.MaterialType} - Factory {s.FactoryCode}";
            ws.Cells[1, 1].Style.Font.Bold = true;
            ws.Cells[1, 1].Style.Font.Size = 14;
            ws.Cells[2, 1].Value = $"Status: {StatusText(s.Status)}   Started: {s.StartedOn:yyyy-MM-dd HH:mm} by {s.StartedBy}" +
                (s.CompletedOn.HasValue ? $"   Completed: {s.CompletedOn:yyyy-MM-dd HH:mm} by {s.CompletedBy}" : "") +
                (s.Status == "Completed" ? "   (System Qty as at completion)" : "   (System Qty as at export time)");
            var h1 = new[] { "Item Code", "Item Name", "UOM", "System Barcodes", "System Qty", "Scanned Barcodes", "Scanned Qty",
                             "Manual Qty", "Total Counted", "Issued During Stock Take", "Issued After Count",
                             "Adjusted Count", "Variance", "Status" };
            WriteHeader(ws, 4, h1);
            var r = 5;
            foreach (var x in rows)
            {
                ws.Cells[r, 1].Value = x.ItemCode; ws.Cells[r, 2].Value = x.ItemName; ws.Cells[r, 3].Value = x.UOM;
                ws.Cells[r, 4].Value = x.SystemBarcodes; ws.Cells[r, 5].Value = x.SystemQty;
                ws.Cells[r, 6].Value = x.ScannedBarcodes; ws.Cells[r, 7].Value = x.ScannedQty;
                ws.Cells[r, 8].Value = x.ManualQty; ws.Cells[r, 9].Value = x.CountedQty;
                ws.Cells[r, 10].Value = x.IssuedQty; ws.Cells[r, 11].Value = x.IssuedAfterCountQty;
                ws.Cells[r, 12].Value = x.AdjustedQty; ws.Cells[r, 13].Value = x.Variance;
                ws.Cells[r, 14].Value = x.Status;
                if (x.Variance < 0) ws.Cells[r, 13].Style.Font.Color.SetColor(System.Drawing.Color.Firebrick);
                else if (x.Variance > 0) ws.Cells[r, 13].Style.Font.Color.SetColor(System.Drawing.Color.DarkOrange);
                r++;
            }
            if (rows.Count > 0)
            {
                ws.Cells[r, 1].Value = "TOTAL";
                foreach (var c in new[] { 4, 5, 6, 7, 8, 9, 10, 11, 12, 13 })
                    ws.Cells[r, c].Formula = $"SUM({ws.Cells[5, c].Address}:{ws.Cells[r - 1, c].Address})";
                ws.Cells[r, 1, r, h1.Length].Style.Font.Bold = true;
            }
            ws.Cells[5, 5, Math.Max(r, 5), 13].Style.Numberformat.Format = "#,##0.00";
            ws.Cells[5, 4, Math.Max(r, 5), 4].Style.Numberformat.Format = "0";
            ws.Cells[5, 6, Math.Max(r, 5), 6].Style.Numberformat.Format = "0";
            Finish(ws, 4, h1.Length);

            // --- Counted entries (scan + manual)
            var we = package.Workbook.Worksheets.Add("Counted Entries");
            // Location shown as Factory / Warehouse / Rack / Shell / Bin, not the Ref No.
            var locations = LoadLocations(con);
            void WriteLocation(ExcelWorksheet sheet, int row, int col, string refNo)
            {
                var loc = FindLocation(locations, refNo);
                sheet.Cells[row, col].Value = loc.Factory;
                sheet.Cells[row, col + 1].Value = loc.Warehouse;
                sheet.Cells[row, col + 2].Value = loc.Rack;
                sheet.Cells[row, col + 3].Value = loc.Shell;
                sheet.Cells[row, col + 4].Value = loc.Bin;
            }

            var h2 = new[] { "Barcode", "Entry Mode", "Status", "Item Code", "Item Name", "UOM",
                             "Factory", "Warehouse", "Rack", "Shell", "Bin",
                             "Stock Qty", "In System", "Remarks", "Counted On", "Counted By",
                             "Confirmed On", "Confirmed By" };
            WriteHeader(we, 1, h2);
            r = 2;
            foreach (var e in entries.OrderBy(e => e.EntryStatus).ThenBy(e => e.CreatedOn))
            {
                we.Cells[r, 1].Value = e.Barcode; we.Cells[r, 2].Value = e.EntryMode;
                we.Cells[r, 3].Value = e.EntryStatus;
                we.Cells[r, 4].Value = e.ItemCode; we.Cells[r, 5].Value = e.ItemName; we.Cells[r, 6].Value = e.UOM;
                WriteLocation(we, r, 7, e.LocationRefNo); we.Cells[r, 12].Value = e.CountedQty;
                we.Cells[r, 13].Value = e.InSystem ? "Yes" : "No"; we.Cells[r, 14].Value = e.Remarks;
                we.Cells[r, 15].Value = e.CreatedOn; we.Cells[r, 16].Value = e.CreatedBy;
                we.Cells[r, 17].Value = e.ConfirmedOn; we.Cells[r, 18].Value = e.ConfirmedBy;
                r++;
            }
            we.Cells[2, 12, Math.Max(r, 2), 12].Style.Numberformat.Format = "#,##0.00";
            we.Cells[2, 15, Math.Max(r, 2), 15].Style.Numberformat.Format = "yyyy-mm-dd hh:mm";
            we.Cells[2, 17, Math.Max(r, 2), 17].Style.Numberformat.Format = "yyyy-mm-dd hh:mm";
            Finish(we, 1, h2.Length);

            // --- System barcodes that were never counted
            var counted = new HashSet<string>(entries.Where(e => e.EntryStatus == "Confirmed" && e.Barcode != null).Select(e => Key(e.Barcode)));
            var wn = package.Workbook.Worksheets.Add("Not Counted Barcodes");
            var h3 = new[] { "Barcode", "Item Code", "Item Name", "UOM", "Factory", "Warehouse", "Rack", "Shell", "Bin", "System Qty" };
            WriteHeader(wn, 1, h3);
            r = 2;
            foreach (var b in system.Where(b => !counted.Contains(Key(b.Barcode))).OrderBy(b => b.ItemCode).ThenBy(b => b.Barcode))
            {
                wn.Cells[r, 1].Value = b.Barcode; wn.Cells[r, 2].Value = b.ItemCode; wn.Cells[r, 3].Value = b.ItemName;
                wn.Cells[r, 4].Value = b.UOM; WriteLocation(wn, r, 5, b.LocationRefNo); wn.Cells[r, 10].Value = b.Balance;
                r++;
            }
            wn.Cells[2, 10, Math.Max(r, 2), 10].Style.Numberformat.Format = "#,##0.00";
            Finish(wn, 1, h3.Length);

            // --- Issuing during the stock take
            var wi = package.Workbook.Worksheets.Add("Issuing During Stock Take");
            var h4 = new[] { "Issued On", "Issue Ref", "Issue Type", "Barcode", "Item Code", "Item Name", "Issued Qty",
                             "To Factory", "Issued By", "Count Status", "Counted On", "Deducted From Count" };
            WriteHeader(wi, 1, h4);
            r = 2;
            foreach (var i in issues)
            {
                wi.Cells[r, 1].Value = i.IssuedOn; wi.Cells[r, 2].Value = i.RefNo; wi.Cells[r, 3].Value = i.IssueType;
                wi.Cells[r, 4].Value = i.Barcode; wi.Cells[r, 5].Value = i.ItemCode; wi.Cells[r, 6].Value = i.ItemName;
                wi.Cells[r, 7].Value = i.Qty; wi.Cells[r, 8].Value = i.ToFactory; wi.Cells[r, 9].Value = i.IssuedBy;
                wi.Cells[r, 10].Value = i.CountState; wi.Cells[r, 11].Value = i.CountedOn; wi.Cells[r, 12].Value = i.AdjustQty;
                r++;
            }
            wi.Cells[2, 1, Math.Max(r, 2), 1].Style.Numberformat.Format = "yyyy-mm-dd hh:mm";
            wi.Cells[2, 11, Math.Max(r, 2), 11].Style.Numberformat.Format = "yyyy-mm-dd hh:mm";
            wi.Cells[2, 7, Math.Max(r, 2), 7].Style.Numberformat.Format = "#,##0.00";
            wi.Cells[2, 12, Math.Max(r, 2), 12].Style.Numberformat.Format = "#,##0.00";
            Finish(wi, 1, h4.Length);

            // --- Start / pause / resume history
            var wl = package.Workbook.Worksheets.Add("Session Log");
            WriteHeader(wl, 1, new[] { "Action", "Date / Time", "By", "Note" });
            r = 2;
            using (var cmd = new SqlCommand(
                "SELECT Action, ActionOn, ActionBy, Note FROM StockTakeSessionLog WHERE SessionId = @Id ORDER BY Id;", con))
            {
                cmd.Parameters.AddWithValue("@Id", sessionId);
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                {
                    wl.Cells[r, 1].Value = rd["Action"] as string; wl.Cells[r, 2].Value = (DateTime)rd["ActionOn"];
                    wl.Cells[r, 3].Value = rd["ActionBy"] as string; wl.Cells[r, 4].Value = rd["Note"] as string;
                    r++;
                }
            }
            wl.Cells[2, 2, Math.Max(r, 2), 2].Style.Numberformat.Format = "yyyy-mm-dd hh:mm";
            Finish(wl, 1, 4);

            var stream = new MemoryStream(package.GetAsByteArray());
            var fileName = $"StockTaking_{s.StockTakeNo}_{s.FactoryCode}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx";
            return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }

        private static void WriteHeader(ExcelWorksheet ws, int row, string[] headers)
        {
            for (int i = 0; i < headers.Length; i++) ws.Cells[row, i + 1].Value = headers[i];
            using var rng = ws.Cells[row, 1, row, headers.Length];
            rng.Style.Font.Bold = true;
            rng.Style.Fill.PatternType = ExcelFillStyle.Solid;
            rng.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.FromArgb(78, 115, 223));
            rng.Style.Font.Color.SetColor(System.Drawing.Color.White);
        }

        private static void Finish(ExcelWorksheet ws, int headerRow, int cols)
        {
            ws.View.FreezePanes(headerRow + 1, 1);
            if (ws.Dimension != null)
            {
                ws.Cells[headerRow, 1, ws.Dimension.End.Row, cols].AutoFilter = true;
                ws.Cells[ws.Dimension.Address].AutoFitColumns(8, 50);
            }
        }

        // ------------------------------------------------------------------
        // Calculations
        // ------------------------------------------------------------------

        private List<ItemWiseRow> BuildItemWise(SqlConnection con, SessionRow s,
            out List<SystemBarcode> system, out List<EntryRow> entries, out List<IssueRow> issues)
        {
            system = LoadSystem(con, s);
            entries = LoadEntries(con, s.Id);
            issues = LoadIssues(con, s);
            ApplyCountTiming(issues, entries);

            var map = new Dictionary<string, ItemWiseRow>();
            ItemWiseRow Row(string code, string name, string uom)
            {
                var k = Key(code);
                if (!map.TryGetValue(k, out var row))
                    map[k] = row = new ItemWiseRow { ItemCode = (code ?? "").Trim() };
                if (string.IsNullOrWhiteSpace(row.ItemName) && !string.IsNullOrWhiteSpace(name)) row.ItemName = name.Trim();
                if (string.IsNullOrWhiteSpace(row.UOM) && !string.IsNullOrWhiteSpace(uom)) row.UOM = uom.Trim();
                return row;
            }

            foreach (var b in system)
            {
                var row = Row(b.ItemCode, b.ItemName, b.UOM);
                row.SystemBarcodes++;
                row.SystemQty += b.Balance;
            }
            foreach (var e in entries)
            {
                var row = Row(e.ItemCode, e.ItemName, e.UOM);
                if (e.EntryMode == "Scan") { row.ScannedBarcodes++; row.ScannedQty += e.CountedQty; }
                else row.ManualQty += e.CountedQty;
            }
            foreach (var i in issues)
            {
                var row = Row(i.ItemCode, i.ItemName, null);
                row.IssuedQty += i.Qty;
                row.IssuedAfterCountQty += i.AdjustQty;
            }

            foreach (var row in map.Values)
            {
                row.CountedQty = row.ScannedQty + row.ManualQty;
                row.AdjustedQty = row.CountedQty - row.IssuedAfterCountQty;
                row.Variance = row.AdjustedQty - row.SystemQty;
                row.Status = row.CountedQty == 0 ? (row.SystemQty > 0 ? "Not Counted" : "-")
                           : row.Variance == 0 ? "Match"
                           : row.Variance < 0 ? "Short" : "Excess";
            }
            return map.Values.OrderBy(r => r.ItemCode).ToList();
        }

        // For each issue, was the barcode counted before it left the store?
        //   counted before issue -> count still includes it, deduct the issued qty
        //   counted after issue  -> count already reflects it, nothing to deduct
        private static void ApplyCountTiming(List<IssueRow> issues, List<EntryRow> entries)
        {
            var counted = entries.Where(e => e.EntryStatus == "Confirmed" && e.Barcode != null)
                                 .GroupBy(e => Key(e.Barcode))
                                 .ToDictionary(g => g.Key, g => g.OrderBy(e => e.CreatedOn).First());
            var remaining = counted.ToDictionary(kv => kv.Key, kv => kv.Value.CountedQty);

            foreach (var i in issues.OrderBy(i => i.IssuedOn))
            {
                if (string.IsNullOrWhiteSpace(i.Barcode) || !counted.TryGetValue(Key(i.Barcode), out var e))
                {
                    i.CountState = "Not counted yet";
                    continue;
                }
                i.CountedOn = e.CreatedOn;
                if (e.CreatedOn < i.IssuedOn)
                {
                    var left = remaining[Key(i.Barcode)];
                    i.AdjustQty = Math.Min(i.Qty, Math.Max(left, 0));
                    remaining[Key(i.Barcode)] = left - i.AdjustQty;
                    i.CountState = "Counted before issue";
                }
                else i.CountState = "Counted after issue";
            }
        }

        // ------------------------------------------------------------------
        // Data access
        // ------------------------------------------------------------------

        private SqlConnection Open()
        {
            var con = new SqlConnection(_cs);
            con.Open();
            return con;
        }

        private static string InventorySql(string materialType) => materialType == "Fabric"
            ? @"SELECT iid.SequenceNumber AS Barcode, im.ItemCode, im.ItemName,
                       ISNULL(NULLIF(im.UOM, ''), inv.UOM) AS UOM, iid.LocationRefNo,
                       ISNULL(NULLIF(loc.FactoryCode, ''), inv.FactoryCode) AS FactoryCode,
                       CAST(ISNULL(iid.QtyMTS, 0)
                            - ISNULL(TRY_CONVERT(DECIMAL(18,2), REPLACE(iid.IssueQty, ',', '')), 0)
                            + ISNULL(TRY_CONVERT(DECIMAL(18,2), REPLACE(iid.ReturnQty, ',', '')), 0) AS DECIMAL(18,2)) AS Balance
                FROM InvoiceItemDetails iid
                LEFT JOIN ItemMaster im ON im.ItemID = iid.ItemID
                LEFT JOIN InvoiceDetails inv ON inv.InvoiceID = iid.InvoiceID
                OUTER APPLY (SELECT TOP 1 l.FactoryCode FROM Location l
                             WHERE l.SequenceNumber = iid.LocationRefNo AND ISNULL(l.IsDeleted, 0) = 0) loc
                WHERE iid.SequenceNumber IS NOT NULL AND iid.SequenceNumber <> ''"
            : @"SELECT d.SequenceNumber AS Barcode, d.ItemCode, d.ItemName, d.UOM, d.LocationRefNo,
                       ISNULL(NULLIF(loc.FactoryCode, ''), h.FactoryCode) AS FactoryCode,
                       CAST(CASE WHEN ISNULL(TRY_CONVERT(DECIMAL(18,2), REPLACE(d.UpdateQty, ',', '')), 0) > 0
                                   OR ISNULL(d.NoCount, 0) > 0   -- split parent: UpdateQty = qty left after split
                                 THEN ISNULL(TRY_CONVERT(DECIMAL(18,2), REPLACE(d.UpdateQty, ',', '')), 0)
                                 ELSE ISNULL(d.Qty, 0) END
                            - ISNULL(TRY_CONVERT(DECIMAL(18,2), REPLACE(d.IssuQty, ',', '')), 0) AS DECIMAL(18,2)) AS Balance
                FROM AccessoriesDetails d
                LEFT JOIN AccessoriesHeaders h ON h.Id = d.HeaderId
                OUTER APPLY (SELECT TOP 1 l.FactoryCode FROM Location l
                             WHERE l.SequenceNumber = d.LocationRefNo AND ISNULL(l.IsDeleted, 0) = 0) loc
                WHERE d.SequenceNumber IS NOT NULL AND d.SequenceNumber <> ''";

        private static SystemBarcode ReadBarcode(SqlDataReader rd) => new SystemBarcode
        {
            Barcode = rd["Barcode"] as string,
            ItemCode = rd["ItemCode"] as string,
            ItemName = rd["ItemName"] as string,
            UOM = rd["UOM"] as string,
            LocationRefNo = rd["LocationRefNo"] as string,
            FactoryCode = rd["FactoryCode"] as string,
            Balance = rd["Balance"] == DBNull.Value ? 0m : (decimal)rd["Balance"]
        };

        private static SystemBarcode LookupBarcode(SqlConnection con, string materialType, string barcode)
        {
            if (string.IsNullOrWhiteSpace(barcode)) return null;
            using var cmd = new SqlCommand($"SELECT TOP 1 * FROM ({InventorySql(materialType)}) inv WHERE inv.Barcode = @Barcode;", con);
            cmd.Parameters.AddWithValue("@Barcode", barcode.Trim());
            using var rd = cmd.ExecuteReader();
            return rd.Read() ? ReadBarcode(rd) : null;
        }

        // Completed -> frozen snapshot; otherwise live balance for the factory.
        private static List<SystemBarcode> LoadSystem(SqlConnection con, SessionRow s)
        {
            var list = new List<SystemBarcode>();
            var sql = s.Status == "Completed"
                ? "SELECT Barcode, ItemCode, ItemName, UOM, LocationRefNo, CAST(NULL AS NVARCHAR(50)) AS FactoryCode, Balance FROM StockTakeSystemSnapshot WHERE SessionId = @Id;"
                : $"SELECT * FROM ({InventorySql(s.MaterialType)}) inv WHERE inv.FactoryCode = @Factory AND inv.Balance > 0;";
            using var cmd = new SqlCommand(sql, con) { CommandTimeout = 120 };
            cmd.Parameters.AddWithValue("@Id", s.Id);
            cmd.Parameters.AddWithValue("@Factory", s.FactoryCode);
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) list.Add(ReadBarcode(rd));
            return list;
        }

        private static List<IssueRow> LoadIssues(SqlConnection con, SessionRow s)
        {
            var sql = s.MaterialType == "Fabric"
                ? @"SELECT d.RollBarcode AS Barcode, d.ItemCode, d.ItemName, CAST(ISNULL(d.Quantity, 0) AS DECIMAL(18,2)) AS Qty,
                           CAST(ISNULL(d.CreatedDate, i.CreatedDate) AS DATETIME) AS IssuedOn, ISNULL(d.CreatedBy, i.CreatedBy) AS IssuedBy,
                           i.TransactionOrderId AS RefNo, CAST('Issue' AS NVARCHAR(50)) AS IssueType, i.ToFactoryCode AS ToFactory
                    FROM IssuingDetails d
                    INNER JOIN Issuing i ON i.Id = d.IssuingId
                    WHERE i.FromFactoryCode = @Factory
                      AND ISNULL(d.CreatedDate, i.CreatedDate) >= @From AND ISNULL(d.CreatedDate, i.CreatedDate) <= ISNULL(@To, GETDATE())
                    ORDER BY IssuedOn;"
                : @"SELECT d.RNumber AS Barcode, d.ItemCode, d.ItemName, CAST(ISNULL(d.IssuQty, 0) AS DECIMAL(18,2)) AS Qty,
                           h.CreatedDate AS IssuedOn, h.CreatedBy AS IssuedBy,
                           ISNULL(NULLIF(h.IssueNumber, ''), h.MRNNumber) AS RefNo, h.IssueType, h.ToFactoryCode AS ToFactory
                    FROM AccessoriesIssuingDetails d
                    INNER JOIN AccessoriesIssuingHeaders h ON h.Id = d.HeaderId
                    WHERE h.FactoryCode = @Factory AND h.CreatedDate >= @From AND h.CreatedDate <= ISNULL(@To, GETDATE())
                    ORDER BY h.CreatedDate;";

            var list = new List<IssueRow>();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Factory", s.FactoryCode);
            cmd.Parameters.AddWithValue("@From", s.StartedOn);
            cmd.Parameters.Add("@To", System.Data.SqlDbType.DateTime).Value = (object)s.CompletedOn ?? DBNull.Value;
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                list.Add(new IssueRow
                {
                    Barcode = rd["Barcode"] as string,
                    ItemCode = rd["ItemCode"] as string,
                    ItemName = rd["ItemName"] as string,
                    Qty = (decimal)rd["Qty"],
                    IssuedOn = rd["IssuedOn"] == DBNull.Value ? s.StartedOn : (DateTime)rd["IssuedOn"],
                    IssuedBy = rd["IssuedBy"] as string,
                    RefNo = rd["RefNo"] as string,
                    IssueType = rd["IssueType"] as string,
                    ToFactory = rd["ToFactory"] as string
                });
            }
            return list;
        }

        // Location Ref No (Location.SequenceNumber) -> its Factory / Warehouse / Rack /
        // Shell / Bin, which is what the screen and Excel show instead of the Ref No.
        private static Dictionary<string, LocationParts> LoadLocations(SqlConnection con)
        {
            var map = new Dictionary<string, LocationParts>(StringComparer.OrdinalIgnoreCase);
            using var cmd = new SqlCommand(@"
                SELECT SequenceNumber, FactoryCode, WareHouseCode, RackName, ShellName, BinName
                FROM Location WHERE ISNULL(IsDeleted, 0) = 0 AND ISNULL(SequenceNumber, '') <> '';", con);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                var key = ((string)rd["SequenceNumber"]).Trim();
                if (map.ContainsKey(key)) continue;
                map[key] = new LocationParts
                {
                    Factory = rd["FactoryCode"] as string,
                    Warehouse = rd["WareHouseCode"] as string,
                    Rack = rd["RackName"] as string,
                    Shell = rd["ShellName"] as string,
                    Bin = rd["BinName"] as string
                };
            }
            return map;
        }

        private static LocationParts FindLocation(Dictionary<string, LocationParts> map, string refNo) =>
            !string.IsNullOrWhiteSpace(refNo) && map.TryGetValue(refNo.Trim(), out var loc) ? loc : new LocationParts();

        private static List<EntryRow> LoadEntries(SqlConnection con, int sessionId)
        {
            var list = new List<EntryRow>();
            using var cmd = new SqlCommand(@"
                SELECT Id, Barcode, EntryMode, EntryStatus, ItemCode, ItemName, UOM, LocationRefNo, SystemQty, CountedQty,
                       InSystem, Remarks, CreatedOn, CreatedBy, ConfirmedOn, ConfirmedBy
                FROM StockTakeEntries WHERE SessionId = @Id ORDER BY Id DESC;", con);
            cmd.Parameters.AddWithValue("@Id", sessionId);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                list.Add(new EntryRow
                {
                    Id = (int)rd["Id"],
                    Barcode = rd["Barcode"] as string,
                    EntryMode = rd["EntryMode"] as string,
                    EntryStatus = rd["EntryStatus"] as string,
                    ItemCode = rd["ItemCode"] as string,
                    ItemName = rd["ItemName"] as string,
                    UOM = rd["UOM"] as string,
                    LocationRefNo = rd["LocationRefNo"] as string,
                    SystemQty = rd["SystemQty"] as decimal?,
                    CountedQty = (decimal)rd["CountedQty"],
                    InSystem = (bool)rd["InSystem"],
                    Remarks = rd["Remarks"] as string,
                    CreatedOn = (DateTime)rd["CreatedOn"],
                    CreatedBy = rd["CreatedBy"] as string,
                    ConfirmedOn = rd["ConfirmedOn"] as DateTime?,
                    ConfirmedBy = rd["ConfirmedBy"] as string
                });
            }
            return list;
        }

        private static string FindDuplicate(SqlConnection con, int sessionId, string barcode, int? exceptId)
        {
            using var cmd = new SqlCommand(@"
                SELECT TOP 1 EntryStatus, CreatedOn, CreatedBy FROM StockTakeEntries
                WHERE SessionId = @Session AND Barcode = @Barcode AND (@Except IS NULL OR Id <> @Except);", con);
            cmd.Parameters.AddWithValue("@Session", sessionId);
            cmd.Parameters.AddWithValue("@Barcode", barcode.Trim());
            cmd.Parameters.AddWithValue("@Except", (object)exceptId ?? DBNull.Value);
            using var rd = cmd.ExecuteReader();
            if (!rd.Read()) return null;
            return $"Barcode {barcode} is already counted ({(DateTime)rd["CreatedOn"]:dd-MMM HH:mm} by {rd["CreatedBy"]}).";
        }

        private int InsertEntry(SqlConnection con, int sessionId, string barcode, string mode, string status, string itemCode,
                                string itemName, string uom, string locationRefNo, decimal? systemQty, decimal countedQty,
                                bool inSystem, string remarks, bool confirmed)
        {
            using var cmd = new SqlCommand(@"
                INSERT INTO StockTakeEntries (SessionId, Barcode, EntryMode, EntryStatus, ItemCode, ItemName, UOM, LocationRefNo,
                                              SystemQty, CountedQty, InSystem, Remarks, CreatedOn, CreatedBy, ConfirmedOn, ConfirmedBy)
                VALUES (@Session, @Barcode, @Mode, @Status, @ItemCode, @ItemName, @UOM, @Loc,
                        @SystemQty, @Qty, @InSystem, @Remarks, GETDATE(), @User,
                        CASE WHEN @Confirmed = 1 THEN GETDATE() END, CASE WHEN @Confirmed = 1 THEN @User END);
                SELECT CAST(SCOPE_IDENTITY() AS INT);", con);
            cmd.Parameters.AddWithValue("@Session", sessionId);
            cmd.Parameters.AddWithValue("@Barcode", (object)barcode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Mode", mode);
            cmd.Parameters.AddWithValue("@Status", status);
            cmd.Parameters.AddWithValue("@ItemCode", (object)itemCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ItemName", (object)itemName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@UOM", (object)uom ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Loc", (object)locationRefNo ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@SystemQty", (object)systemQty ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Qty", countedQty);
            cmd.Parameters.AddWithValue("@InSystem", inSystem);
            cmd.Parameters.AddWithValue("@Remarks", (object)NullIfBlank(remarks) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@User", CurrentUser);
            cmd.Parameters.AddWithValue("@Confirmed", confirmed ? 1 : 0);
            return (int)cmd.ExecuteScalar();
        }

        private static SessionRow GetSession(SqlConnection con, SqlTransaction tx, int id)
        {
            using var cmd = new SqlCommand("SELECT * FROM StockTakeSessions WHERE Id = @Id;", con, tx);
            cmd.Parameters.AddWithValue("@Id", id);
            using var rd = cmd.ExecuteReader();
            if (!rd.Read()) return null;
            return new SessionRow
            {
                Id = (int)rd["Id"],
                StockTakeNo = rd["StockTakeNo"] as string,
                MaterialType = rd["MaterialType"] as string,
                FactoryCode = rd["FactoryCode"] as string,
                Remarks = rd["Remarks"] as string,
                Status = rd["Status"] as string,
                StartedOn = (DateTime)rd["StartedOn"],
                StartedBy = rd["StartedBy"] as string,
                CompletedOn = rd["CompletedOn"] as DateTime?,
                CompletedBy = rd["CompletedBy"] as string
            };
        }

        private static string CheckOpen(SessionRow s)
        {
            if (s == null) return "Stock take not found.";
            if (s.Status == "Paused") return $"Stock take {s.StockTakeNo} is paused. Resume it to continue counting.";
            if (s.Status == "Completed") return $"Stock take {s.StockTakeNo} is completed - no more changes allowed.";
            return null;
        }

        private void Log(SqlConnection con, SqlTransaction tx, int sessionId, string action, string note)
        {
            using var cmd = new SqlCommand(@"
                INSERT INTO StockTakeSessionLog (SessionId, Action, ActionOn, ActionBy, Note)
                VALUES (@Id, @Action, GETDATE(), @User, @Note);", con, tx);
            cmd.Parameters.AddWithValue("@Id", sessionId);
            cmd.Parameters.AddWithValue("@Action", action);
            cmd.Parameters.AddWithValue("@User", CurrentUser);
            cmd.Parameters.AddWithValue("@Note", (object)NullIfBlank(note) ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        private static string StatusText(string status) => status == "InProgress" ? "in progress" : (status ?? "").ToLower();

        private static string NullIfBlank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        private class SessionRow
        {
            public int Id { get; set; }
            public string StockTakeNo { get; set; }
            public string MaterialType { get; set; }
            public string FactoryCode { get; set; }
            public string Remarks { get; set; }
            public string Status { get; set; }
            public DateTime StartedOn { get; set; }
            public string StartedBy { get; set; }
            public DateTime? CompletedOn { get; set; }
            public string CompletedBy { get; set; }
        }

        private class SystemBarcode
        {
            public string Barcode { get; set; }
            public string ItemCode { get; set; }
            public string ItemName { get; set; }
            public string UOM { get; set; }
            public string LocationRefNo { get; set; }
            public string FactoryCode { get; set; }
            public decimal Balance { get; set; }
        }

        private class LocationParts
        {
            public string Factory { get; set; }
            public string Warehouse { get; set; }
            public string Rack { get; set; }
            public string Shell { get; set; }
            public string Bin { get; set; }
        }

        private class EntryRow
        {
            public int Id { get; set; }
            public string Barcode { get; set; }
            public string EntryMode { get; set; }
            public string EntryStatus { get; set; }
            public string ItemCode { get; set; }
            public string ItemName { get; set; }
            public string UOM { get; set; }
            public string LocationRefNo { get; set; }
            public decimal? SystemQty { get; set; }
            public decimal CountedQty { get; set; }
            public bool InSystem { get; set; }
            public string Remarks { get; set; }
            public DateTime CreatedOn { get; set; }
            public string CreatedBy { get; set; }
            public DateTime? ConfirmedOn { get; set; }
            public string ConfirmedBy { get; set; }
        }

        private class IssueRow
        {
            public string Barcode { get; set; }
            public string ItemCode { get; set; }
            public string ItemName { get; set; }
            public decimal Qty { get; set; }
            public DateTime IssuedOn { get; set; }
            public string IssuedBy { get; set; }
            public string RefNo { get; set; }
            public string IssueType { get; set; }
            public string ToFactory { get; set; }
            public string CountState { get; set; }
            public DateTime? CountedOn { get; set; }
            public decimal AdjustQty { get; set; }
        }

        public class ItemWiseRow
        {
            public string ItemCode { get; set; }
            public string ItemName { get; set; }
            public string UOM { get; set; }
            public int SystemBarcodes { get; set; }
            public decimal SystemQty { get; set; }
            public int ScannedBarcodes { get; set; }
            public decimal ScannedQty { get; set; }
            public decimal ManualQty { get; set; }
            public decimal CountedQty { get; set; }
            public decimal IssuedQty { get; set; }
            public decimal IssuedAfterCountQty { get; set; }
            public decimal AdjustedQty { get; set; }
            public decimal Variance { get; set; }
            public string Status { get; set; }
        }
    }
}
