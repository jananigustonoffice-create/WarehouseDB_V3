using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace StoresManagementSystem.Controllers
{
    // Logs History > Barcodewise Log.
    // Scan or type ONE barcode (fabric roll SequenceNumber or accessories Ref No)
    // and see everything that ever happened to it, oldest first:
    //   Accessories: received (invoice), created by split / excess, stored and
    //   location moves (Unloading), split off children, Barcode Mismatch
    //   corrections, issues (MRN No / Issue No / line / PO / style), returns,
    //   stock take counts.
    //   Fabric: received (invoice), created by split, arriving / inspection /
    //   storing / mismatch / location moves (Unloading), split off children,
    //   issues (transaction no, from -> to), stock take counts.
    // Raw ADO.NET like the other report screens. Tables some installs may not
    // have yet (created on first use elsewhere) are checked for first.
    [Authorize]
    public class BarcodeLogController : Controller
    {
        private readonly string _cs;

        public BarcodeLogController(IConfiguration config)
        {
            _cs = config.GetConnectionString("DefaultConnection");
        }

        public IActionResult Index(string barcode = null)
        {
            ViewBag.Barcode = barcode;
            return View();
        }

        private class LogEvent
        {
            public DateTime? Date { get; set; }
            public string Kind { get; set; }
            public string Title { get; set; }
            public decimal? Qty { get; set; }
            public string By { get; set; }
            public List<string[]> Details { get; } = new List<string[]>();
            public string Link { get; set; }   // another barcode to open

            public LogEvent Add(string label, object value)
            {
                var text = value switch
                {
                    null => null,
                    DateTime d => d.ToString("dd-MM-yyyy"),
                    decimal m => m.ToString("#,##0.##", CultureInfo.InvariantCulture),
                    _ => value.ToString()
                };
                if (!string.IsNullOrWhiteSpace(text)) Details.Add(new[] { label, text.Trim() });
                return this;
            }
        }

        private static string S(object v) => v == null || v == DBNull.Value ? null : Convert.ToString(v)?.Trim();
        private static decimal? D(object v) => v == null || v == DBNull.Value ? null : Convert.ToDecimal(v);
        private static DateTime? T(object v) => v == null || v == DBNull.Value ? null : Convert.ToDateTime(v);
        private static decimal Q(object v)
        {
            var s = S(v);
            return !string.IsNullOrEmpty(s) && decimal.TryParse(s.Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : 0m;
        }

        private static string JoinLocation(params string[] parts) =>
            string.Join(" / ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()));

        // GET: BarcodeLog/Get?barcode=...
        [HttpGet]
        public IActionResult Get(string barcode)
        {
            if (string.IsNullOrWhiteSpace(barcode))
                return Json(new { success = false, message = "Scan or type a barcode." });
            barcode = barcode.Trim();

            try
            {
                using var con = new SqlConnection(_cs);
                con.Open();

                var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = new SqlCommand(@"SELECT name FROM sys.tables WHERE name IN
                    ('AccessoriesSplitHistory','AccessoriesExcessHistory','AccessoriesQtyAdjustLog','AccessoriesReturns',
                     'AccessoriesIssuingDetails','AccessoriesIssuingHeaders','StockTakeEntries','StockTakeSessions','Unloading');", con))
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read()) tables.Add((string)rd[0]);

                var result = GetAccessories(con, tables, barcode) ?? GetFabric(con, tables, barcode);
                if (result == null)
                    return Json(new { success = false, message = $"Barcode '{barcode}' not found in Fabric or Accessories." });
                return Json(result);
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading the log: " + ex.Message });
            }
        }

        // ------------------------------------------------------------------
        // Accessories
        // ------------------------------------------------------------------
        private object GetAccessories(SqlConnection con, HashSet<string> tables, string barcode)
        {
            Dictionary<string, object> row = null;
            using (var cmd = new SqlCommand(@"
                SELECT TOP 1 d.SequenceNumber, d.ItemCode, d.ItemName, d.UOM, d.PONumber, d.BatchNo, d.ContainerNo,
                       d.Qty, d.UpdateQty, d.IssuQty, ISNULL(d.NoCount, 0) AS NoCount, d.LocationRefNo, d.ModifiedBy, d.LastUpdated,
                       c.ColorName, sz.SizeCode,
                       h.InvoiceNumber, h.InvoiceDate, h.FactoryCode, h.ImpNo, h.CreatedBy AS HeaderBy, h.CreatedOn AS HeaderOn,
                       ISNULL(sup.SName, h.SupplierCode) AS Supplier, ISNULL(b.BName, h.BuyerCode) AS Buyer,
                       loc.FactoryCode AS LocFactory, loc.WareHouseCode, loc.RackName, loc.ShellName, loc.BinName
                FROM AccessoriesDetails d
                LEFT JOIN AccessoriesHeaders h ON h.Id = d.HeaderId
                LEFT JOIN ColorMasters c ON c.ColorId = d.ColorId
                LEFT JOIN SizeMasters sz ON sz.SizeID = d.SizeId
                LEFT JOIN Supplier sup ON sup.SCode = h.SupplierCode
                LEFT JOIN Buyer b ON b.BCode = h.BuyerCode
                OUTER APPLY (SELECT TOP 1 l.FactoryCode, l.WareHouseCode, l.RackName, l.ShellName, l.BinName FROM Location l
                             WHERE l.SequenceNumber = d.LocationRefNo AND ISNULL(l.IsDeleted, 0) = 0) loc
                WHERE d.SequenceNumber = @B
                ORDER BY d.Id DESC;", con))
            {
                cmd.Parameters.AddWithValue("@B", barcode);
                using var rd = cmd.ExecuteReader();
                if (!rd.Read()) return null;
                row = Enumerable.Range(0, rd.FieldCount).ToDictionary(rd.GetName, rd.GetValue);
            }

            var uom = S(row["UOM"]);
            var events = new List<LogEvent>();
            string parent = null;
            var children = new List<object>();

            // How the barcode came to exist.
            if (tables.Contains("AccessoriesSplitHistory"))
                Query(con, "SELECT ParentRNumber, SplitQty, SplitDate, SplitBy FROM AccessoriesSplitHistory WHERE ChildRNumber = @B;", barcode, rd =>
                {
                    parent = S(rd["ParentRNumber"]);
                    events.Add(new LogEvent { Date = T(rd["SplitDate"]), Kind = "split-in", Title = "Created by split", Qty = D(rd["SplitQty"]), By = S(rd["SplitBy"]), Link = parent }
                        .Add("From parent", parent));
                });
            if (tables.Contains("AccessoriesExcessHistory"))
                Query(con, "SELECT ParentRNumber, ExcessQty, CreatedDate, CreatedBy FROM AccessoriesExcessHistory WHERE ChildRNumber = @B;", barcode, rd =>
                {
                    parent = S(rd["ParentRNumber"]);
                    events.Add(new LogEvent { Date = T(rd["CreatedDate"]), Kind = "excess", Title = "Created as excess label (Barcode Mismatch)", Qty = D(rd["ExcessQty"]), By = S(rd["CreatedBy"]), Link = parent }
                        .Add("Against barcode", parent));
                });
            if (tables.Contains("AccessoriesReturns"))
                Query(con, "SELECT RefNo, ReturnNo, ReturnQty, Remarks, ReturnedBy, ReturnedOn FROM AccessoriesReturns WHERE ReturnBarcode = @B;", barcode, rd =>
                {
                    parent = S(rd["RefNo"]);
                    events.Add(new LogEvent { Date = T(rd["ReturnedOn"]), Kind = "return", Title = "Created by return", Qty = D(rd["ReturnQty"]), By = S(rd["ReturnedBy"]), Link = parent }
                        .Add("Returned from barcode", parent)
                        .Add("Return No", S(rd["ReturnNo"]))
                        .Add("Remarks", S(rd["Remarks"])));
                });
            if (parent == null)
            {
                events.Add(new LogEvent { Date = T(row["HeaderOn"]) ?? T(row["InvoiceDate"]), Kind = "received", Title = "Received", Qty = Q(row["Qty"]), By = S(row["HeaderBy"]) }
                    .Add("Invoice", S(row["InvoiceNumber"]))
                    .Add("Invoice date", T(row["InvoiceDate"]))
                    .Add("Supplier", S(row["Supplier"]))
                    .Add("Buyer", S(row["Buyer"]))
                    .Add("IMP No", S(row["ImpNo"]))
                    .Add("PO", S(row["PONumber"]))
                    .Add("Factory", S(row["FactoryCode"])));
            }

            // Stored / location moves.
            if (tables.Contains("Unloading"))
                AddUnloading(con, barcode, events);

            // Split off from this barcode.
            if (tables.Contains("AccessoriesSplitHistory"))
                Query(con, "SELECT ChildRNumber, SplitQty, RemainingQty, SplitDate, SplitBy FROM AccessoriesSplitHistory WHERE ParentRNumber = @B ORDER BY SplitDate, Id;", barcode, rd =>
                {
                    var child = S(rd["ChildRNumber"]);
                    children.Add(new { barcode = child, qty = D(rd["SplitQty"]), how = "Split" });
                    events.Add(new LogEvent { Date = T(rd["SplitDate"]), Kind = "split-out", Title = "Split - new barcode " + child, Qty = D(rd["SplitQty"]), By = S(rd["SplitBy"]), Link = child }
                        .Add("New barcode", child)
                        .Add("Left on this barcode", D(rd["RemainingQty"])));
                });

            // Barcode Mismatch corrections.
            if (tables.Contains("AccessoriesQtyAdjustLog"))
                Query(con, "SELECT OldQty, ExcessQty, ShortQty, NewQty, ExcessRNumber, AdjustedBy, AdjustedOn FROM AccessoriesQtyAdjustLog WHERE RNumber = @B;", barcode, rd =>
                {
                    var ex = D(rd["ExcessQty"]) ?? 0; var sh = D(rd["ShortQty"]) ?? 0;
                    events.Add(new LogEvent { Date = T(rd["AdjustedOn"]), Kind = "adjust", Title = "Update Qty corrected (Barcode Mismatch)", Qty = ex - sh, By = S(rd["AdjustedBy"]), Link = S(rd["ExcessRNumber"]) }
                        .Add("Old qty", D(rd["OldQty"]))
                        .Add("Excess (+)", ex > 0 ? ex : null)
                        .Add("Short (-)", sh > 0 ? sh : null)
                        .Add("New Update Qty", D(rd["NewQty"]))
                        .Add("Excess label", S(rd["ExcessRNumber"])));
                });
            if (tables.Contains("AccessoriesExcessHistory"))
                Query(con, "SELECT ChildRNumber, ExcessQty FROM AccessoriesExcessHistory WHERE ParentRNumber = @B;", barcode, rd =>
                    children.Add(new { barcode = S(rd["ChildRNumber"]), qty = D(rd["ExcessQty"]), how = "Excess" }));

            // Issues - full per-transaction detail.
            if (tables.Contains("AccessoriesIssuingDetails") && tables.Contains("AccessoriesIssuingHeaders"))
                Query(con, @"
                    SELECT h.IssueType, h.MRNNumber, h.IssueNumber, h.FactoryCode, h.ToFactoryCode, h.LineNumber, h.PONumber, h.Style,
                           h.IssueDate, h.CreatedDate, h.CreatedBy, d.IssuQty
                    FROM AccessoriesIssuingDetails d
                    INNER JOIN AccessoriesIssuingHeaders h ON h.Id = d.HeaderId
                    WHERE d.RNumber = @B;", barcode, rd =>
                {
                    var type = S(rd["IssueType"]);
                    var inter = string.Equals(type, "InterFactory", StringComparison.OrdinalIgnoreCase);
                    events.Add(new LogEvent { Date = T(rd["CreatedDate"]) ?? T(rd["IssueDate"]), Kind = "issue",
                            Title = inter ? "Issued - inter factory transfer" : "Issued" + (type != null ? " (" + type + ")" : ""),
                            Qty = D(rd["IssuQty"]), By = S(rd["CreatedBy"]) }
                        .Add("MRN No", S(rd["MRNNumber"]))
                        .Add("Issue No", S(rd["IssueNumber"]))
                        .Add("Issue date", T(rd["IssueDate"]))
                        .Add("From factory", S(rd["FactoryCode"]))
                        .Add("To factory", S(rd["ToFactoryCode"]))
                        .Add("Line", S(rd["LineNumber"]))
                        .Add("PO", S(rd["PONumber"]))
                        .Add("Style", S(rd["Style"])));
                });

            // Returns scanned against this barcode. When the return got its own
            // new barcode, the stock went onto that one (linked) - not back here.
            if (tables.Contains("AccessoriesReturns"))
                Query(con, "SELECT ReturnNo, ReturnType, FactoryCode, FromFactoryCode, ReturnQty, Remarks, ReturnedBy, ReturnedOn, ReturnBarcode FROM AccessoriesReturns WHERE RefNo = @B;", barcode, rd =>
                    events.Add(new LogEvent { Date = T(rd["ReturnedOn"]), Kind = "return",
                                              Title = S(rd["ReturnBarcode"]) != null ? "Returned - new barcode " + S(rd["ReturnBarcode"]) : "Returned",
                                              Qty = D(rd["ReturnQty"]), By = S(rd["ReturnedBy"]), Link = S(rd["ReturnBarcode"]) }
                        .Add("New return barcode", S(rd["ReturnBarcode"]))
                        .Add("Return No", S(rd["ReturnNo"]))
                        .Add("From factory", S(rd["FromFactoryCode"]))
                        .Add("Into factory", S(rd["FactoryCode"]))
                        .Add("Remarks", S(rd["Remarks"]))));

            AddStockTakes(con, tables, barcode, events);

            var qty = Q(row["Qty"]);
            var updateQty = Q(row["UpdateQty"]);
            var noCount = Convert.ToInt32(row["NoCount"]);
            var baseQty = updateQty > 0 || noCount > 0 ? updateQty : qty;
            var issued = Q(row["IssuQty"]);
            // Returns added back onto this same barcode (no new return barcode).
            var returnedBack = 0m;
            if (tables.Contains("AccessoriesReturns"))
                Query(con, "SELECT ISNULL(SUM(ReturnQty), 0) AS ReturnQty FROM AccessoriesReturns WHERE RefNo = @B AND ReturnBarcode IS NULL;", barcode, rd => returnedBack = Convert.ToDecimal(rd["ReturnQty"]));
            var balance = baseQty - issued + returnedBack;

            return new
            {
                success = true,
                type = "Accessories",
                barcode = S(row["SequenceNumber"]),
                uom,
                summary = new
                {
                    itemCode = S(row["ItemCode"]),
                    itemName = S(row["ItemName"]),
                    status = balance <= 0 ? (noCount > 0 ? "Closed (split)" : "Fully issued") : "In stock",
                    fields = new[]
                    {
                        new[] { "Colour", S(row["ColorName"]) },
                        new[] { "Size", S(row["SizeCode"]) },
                        new[] { "PO", S(row["PONumber"]) },
                        new[] { "Batch", S(row["BatchNo"]) },
                        new[] { "Container", S(row["ContainerNo"]) },
                        new[] { "Invoice", S(row["InvoiceNumber"]) },
                        new[] { "Supplier", S(row["Supplier"]) },
                        new[] { "Buyer", S(row["Buyer"]) }
                    }.Where(f => !string.IsNullOrWhiteSpace(f[1])).ToArray(),
                    location = JoinLocation(S(row["LocFactory"]), S(row["WareHouseCode"]), S(row["RackName"]), S(row["ShellName"]), S(row["BinName"])),
                    qtys = new[]
                    {
                        new object[] { "Received", qty },
                        new object[] { "Update Qty", baseQty },
                        new object[] { "Issued", issued },
                        new object[] { "Returned", returnedBack },
                        new object[] { "Balance", balance }
                    }
                },
                parent,
                children,
                events = Order(events)
            };
        }

        // ------------------------------------------------------------------
        // Fabric
        // ------------------------------------------------------------------
        private object GetFabric(SqlConnection con, HashSet<string> tables, string barcode)
        {
            Dictionary<string, object> row = null;
            using (var cmd = new SqlCommand(@"
                SELECT TOP 1 iid.SequenceNumber, iid.RollNumber, iid.PONumber, iid.Quality, iid.Colour, iid.LotNo, iid.QtyMTS,
                       iid.CutWidth, iid.GSM, iid.NetWeightKG, iid.Status, iid.Comment, iid.PassQty, iid.RejectQty,
                       iid.IssueQty, iid.ReturnQty, iid.CreatedAt, iid.CreatedBy, iid.UpdatedAt, iid.ModifiedBy,
                       im.ItemCode, im.ItemName, ISNULL(NULLIF(im.UOM, ''), i.UOM) AS UOM,
                       i.InvoiceNumber, i.InvoiceDate, i.FactoryCode, i.IMPNo,
                       ISNULL(sup.SName, i.SCode) AS Supplier, ISNULL(b.BName, i.BCode) AS Buyer,
                       loc.FactoryCode AS LocFactory, loc.WareHouseCode, loc.RackName, loc.ShellName, loc.BinName
                FROM InvoiceItemDetails iid
                LEFT JOIN InvoiceDetails i ON i.InvoiceID = iid.InvoiceID
                LEFT JOIN ItemMaster im ON im.ItemID = iid.ItemID
                LEFT JOIN Supplier sup ON sup.SCode = i.SCode
                LEFT JOIN Buyer b ON b.BCode = i.BCode
                OUTER APPLY (SELECT TOP 1 l.FactoryCode, l.WareHouseCode, l.RackName, l.ShellName, l.BinName FROM Location l
                             WHERE l.SequenceNumber = iid.LocationRefNo AND ISNULL(l.IsDeleted, 0) = 0) loc
                WHERE iid.SequenceNumber = @B
                ORDER BY iid.InvoiceItemID DESC;", con))
            {
                cmd.Parameters.AddWithValue("@B", barcode);
                using var rd = cmd.ExecuteReader();
                if (!rd.Read()) return null;
                row = Enumerable.Range(0, rd.FieldCount).ToDictionary(rd.GetName, rd.GetValue);
            }

            var events = new List<LogEvent>();
            var children = new List<object>();
            const string splitPrefix = "Split from parent roll ";
            var comment = S(row["Comment"]) ?? "";
            string parent = comment.StartsWith(splitPrefix) ? comment.Substring(splitPrefix.Length).Trim() : null;

            // Rolls split off this one (their Comment names this roll).
            decimal splitOffTotal = 0;
            Query(con, @"SELECT SequenceNumber, QtyMTS, CreatedAt, CreatedBy FROM InvoiceItemDetails
                         WHERE Comment = @C ORDER BY CreatedAt;", splitPrefix + barcode, rd =>
            {
                var child = S(rd["SequenceNumber"]);
                var q = D(rd["QtyMTS"]) ?? 0;
                splitOffTotal += q;
                children.Add(new { barcode = child, qty = (decimal?)q, how = "Split" });
                events.Add(new LogEvent { Date = T(rd["CreatedAt"]), Kind = "split-out", Title = "Split - new roll " + child, Qty = q, By = S(rd["CreatedBy"]), Link = child }
                    .Add("New roll", child));
            });

            var qtyNow = D(row["QtyMTS"]) ?? 0;
            if (parent != null)
            {
                events.Add(new LogEvent { Date = T(row["CreatedAt"]), Kind = "split-in", Title = "Created by split", Qty = qtyNow + splitOffTotal, By = S(row["CreatedBy"]), Link = parent }
                    .Add("From parent roll", parent));
            }
            else
            {
                events.Add(new LogEvent { Date = T(row["CreatedAt"]) ?? T(row["InvoiceDate"]), Kind = "received", Title = "Received", Qty = qtyNow + splitOffTotal, By = S(row["CreatedBy"]) }
                    .Add("Invoice", S(row["InvoiceNumber"]))
                    .Add("Invoice date", T(row["InvoiceDate"]))
                    .Add("Supplier", S(row["Supplier"]))
                    .Add("Buyer", S(row["Buyer"]))
                    .Add("IMP No", S(row["IMPNo"]))
                    .Add("PO", S(row["PONumber"]))
                    .Add("Roll No", S(row["RollNumber"]))
                    .Add("Lot", S(row["LotNo"]))
                    .Add("Factory", S(row["FactoryCode"])));
            }

            // Arriving (inspection / stored / mismatch) and location moves.
            if (tables.Contains("Unloading"))
                AddUnloading(con, barcode, events);

            // Inspection result is kept on the roll itself (no separate log / date).
            var pass = Q(row["PassQty"]); var reject = Q(row["RejectQty"]);

            // Issues.
            Query(con, @"
                SELECT i.TransactionOrderId, i.FromFactoryCode, i.ToFactoryCode, i.ToWarehouseCode, i.TransactionDate, i.Remarks,
                       d.Quantity, d.LocationBarcode, ISNULL(d.CreatedDate, i.CreatedDate) AS IssuedOn, ISNULL(d.CreatedBy, i.CreatedBy) AS IssuedBy
                FROM IssuingDetails d
                INNER JOIN Issuing i ON i.Id = d.IssuingId
                WHERE d.RollBarcode = @B;", barcode, rd =>
            {
                var to = S(rd["ToFactoryCode"]) ?? S(rd["ToWarehouseCode"]);
                events.Add(new LogEvent { Date = T(rd["IssuedOn"]), Kind = "issue", Title = "Issued", Qty = D(rd["Quantity"]), By = S(rd["IssuedBy"]) }
                    .Add("Transaction No", S(rd["TransactionOrderId"]))
                    .Add("Transaction date", T(rd["TransactionDate"]))
                    .Add("From factory", S(rd["FromFactoryCode"]))
                    .Add("To", to)
                    .Add("Picked from location", S(rd["LocationBarcode"]))
                    .Add("Remarks", S(rd["Remarks"])));
            });

            AddStockTakes(con, tables, barcode, events);

            var issued = Q(row["IssueQty"]);
            var returned = Q(row["ReturnQty"]);
            var balance = qtyNow - issued + returned;

            return new
            {
                success = true,
                type = "Fabric",
                barcode = S(row["SequenceNumber"]),
                uom = S(row["UOM"]) ?? "m",
                summary = new
                {
                    itemCode = S(row["ItemCode"]),
                    itemName = S(row["ItemName"]),
                    status = S(row["Status"]),
                    fields = new[]
                    {
                        new[] { "Roll No", S(row["RollNumber"]) },
                        new[] { "Quality", S(row["Quality"]) },
                        new[] { "Colour", S(row["Colour"]) },
                        new[] { "Lot", S(row["LotNo"]) },
                        new[] { "PO", S(row["PONumber"]) },
                        new[] { "Width", S(row["CutWidth"]) },
                        new[] { "GSM", S(row["GSM"]) },
                        new[] { "Net weight (kg)", S(row["NetWeightKG"]) },
                        new[] { "Inspection", pass > 0 || reject > 0 ? $"Pass {pass:#,##0.##} / Reject {reject:#,##0.##}" : null },
                        new[] { "Invoice", S(row["InvoiceNumber"]) },
                        new[] { "Supplier", S(row["Supplier"]) },
                        new[] { "Buyer", S(row["Buyer"]) }
                    }.Where(f => !string.IsNullOrWhiteSpace(f[1])).ToArray(),
                    location = JoinLocation(S(row["LocFactory"]), S(row["WareHouseCode"]), S(row["RackName"]), S(row["ShellName"]), S(row["BinName"])),
                    qtys = new[]
                    {
                        new object[] { "Received", qtyNow + splitOffTotal },
                        new object[] { "Split off", splitOffTotal },
                        new object[] { "Issued", issued },
                        new object[] { "Returned", returned },
                        new object[] { "Balance", balance }
                    }
                },
                parent,
                children,
                events = Order(events)
            };
        }

        // ------------------------------------------------------------------
        // Shared
        // ------------------------------------------------------------------
        private static void Query(SqlConnection con, string sql, string param, Action<SqlDataReader> each)
        {
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue(sql.Contains("@C") ? "@C" : "@B", param);
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) each(rd);
        }

        // Unloading holds arriving scans (Inspection / Stored / Mismatch), accessories
        // storing (AccStored) and location moves (LocationUpdate / AccLocationUpdate).
        private static void AddUnloading(SqlConnection con, string barcode, List<LogEvent> events)
        {
            Query(con, @"
                SELECT u.RollStatus, u.Location, u.Comment, ISNULL(u.ScannedAt, u.CreatedAt) AS EventAt, ISNULL(u.ModifiedBy, u.CreatedBy) AS DoneBy,
                       l.FactoryCode, l.WareHouseCode, l.RackName, l.ShellName, l.BinName
                FROM Unloading u
                OUTER APPLY (SELECT TOP 1 lx.FactoryCode, lx.WareHouseCode, lx.RackName, lx.ShellName, lx.BinName FROM Location lx
                             WHERE lx.SequenceNumber = u.Location AND ISNULL(lx.IsDeleted, 0) = 0) l
                WHERE u.ReferenceNumber = @B;", barcode, rd =>
            {
                var status = S(rd["RollStatus"]) ?? "";
                var (kind, title) = status switch
                {
                    "Stored" => ("store", "Stored (Arriving)"),
                    "AccStored" => ("store", "Stored (Arriving)"),
                    "Inspection" => ("inspect", "Sent to inspection (Arriving)"),
                    "Mismatch" => ("mismatch", "Marked as mismatch (Arriving)"),
                    "LocationUpdate" => ("move", "Location changed"),
                    "AccLocationUpdate" => ("move", "Location changed"),
                    _ => ("move", string.IsNullOrEmpty(status) ? "Location scan" : status)
                };
                events.Add(new LogEvent { Date = T(rd["EventAt"]), Kind = kind, Title = title, By = S(rd["DoneBy"]) }
                    .Add("Location", JoinLocation(S(rd["FactoryCode"]), S(rd["WareHouseCode"]), S(rd["RackName"]), S(rd["ShellName"]), S(rd["BinName"])))
                    .Add("Location Ref No", S(rd["Location"]))
                    .Add("Note", S(rd["Comment"])));
            });
        }

        private static void AddStockTakes(SqlConnection con, HashSet<string> tables, string barcode, List<LogEvent> events)
        {
            if (!tables.Contains("StockTakeEntries") || !tables.Contains("StockTakeSessions")) return;
            Query(con, @"
                SELECT s.StockTakeNo, s.Status, e.EntryMode, e.CountedQty, e.SystemQty, e.CreatedOn, e.CreatedBy
                FROM StockTakeEntries e
                INNER JOIN StockTakeSessions s ON s.Id = e.SessionId
                WHERE e.Barcode = @B AND e.EntryStatus = 'Confirmed';", barcode, rd =>
                events.Add(new LogEvent { Date = T(rd["CreatedOn"]), Kind = "stocktake", Title = "Counted in stock take", Qty = D(rd["CountedQty"]), By = S(rd["CreatedBy"]) }
                    .Add("Stock take No", S(rd["StockTakeNo"]))
                    .Add("Stock take status", S(rd["Status"]))
                    .Add("Entry", S(rd["EntryMode"]))
                    .Add("System qty then", D(rd["SystemQty"]))));
        }

        private static IEnumerable<object> Order(List<LogEvent> events) =>
            events.OrderBy(e => e.Date ?? DateTime.MinValue)
                  .Select(e => new { date = e.Date, kind = e.Kind, title = e.Title, qty = e.Qty, by = e.By, details = e.Details, link = e.Link });
    }
}
