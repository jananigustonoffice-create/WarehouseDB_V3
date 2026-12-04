using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using StoresManagementSystem.Models;

namespace StoresManagementSystem.Controllers
{
    // Accessories Wall Display: a read-only, auto-refreshing, big-type screen
    // for a wall-mounted TV. One scene per audience (Stores, MD Room,
    // Merchandising, Cutting / Production) plus a command-center overview.
    // Rule-based and computed live from existing tables - no new tables.
    // Each data section is loaded independently: if one query fails the rest
    // of the screen still works and the failure is listed in Unavailable.
    [Authorize]
    public class AccessoriesWallController : Controller
    {
        private const int LookbackDays = 90;
        private const int TrendWindowDays = 30;
        private const int HighRiskDays = 15;
        private const int MediumRiskDays = 30;
        private const int TopN = 6;
        private const int AgedDays = 90;

        private readonly string _cs;

        public AccessoriesWallController(IConfiguration configuration)
        {
            _cs = configuration.GetConnectionString("DefaultConnection") ?? "";
        }

        // Full page with the first data set embedded (no loading flash).
        public IActionResult Index()
        {
            try { return View(Build()); }
            catch (Exception)
            {
                // Database unreachable: still show the page; it will keep retrying.
                var empty = new WallData();
                empty.Unavailable.Add("Database");
                return View(empty);
            }
        }

        // Polled by the page every few minutes.
        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult Data()
        {
            try { return Json(Build()); }
            catch (Exception) { return StatusCode(503); }
        }

        // ------------------------------------------------------------------
        private class ReqLine
        {
            public string Po = "", Style = "", Colour = "", Buy = "", Code = "", Desc = "", Supplier = "";
            public decimal ToBeIssue;
        }

        private T Try<T>(WallData d, string section, Func<T> load, T fallback)
        {
            try { return load(); }
            catch (Exception)
            {
                if (!d.Unavailable.Contains(section)) d.Unavailable.Add(section);
                return fallback;
            }
        }

        private WallData Build()
        {
            var d = new WallData();
            var today = DateTime.Today;

            using var con = new SqlConnection(_cs);
            con.Open();

            var stock = Try(d, "Stock", () => LoadStock(con), new Dictionary<string, (string Name, decimal Bal)>());
            var iss = Try(d, "Issuance", () => LoadIssuance(con), new Dictionary<string, (decimal Q90, decimal L30, decimal P30)>());
            var lines = Try(d, "Requirements", () => LoadRequirements(con), new List<ReqLine>());
            var (recvToday, recvCount, recv7) = Try(d, "Receipts", () => LoadReceipts(con, today), (0m, 0, 0m));
            var (notStored, holdReject) = Try(d, "Put-away", () => LoadPutAway(con), (0, 0));
            var issuedRows = Try(d, "Issues today", () => LoadIssuedToday(con, today), new List<(string Type, string Line, int Vouchers, decimal Qty)>());

            // ---------------- stock-level analysis ----------------
            int outOfStock = 0, urgent = 0, medium = 0, idle = 0, stocked = 0, moving = 0;
            var stockOuts = new List<WallStockItem>();
            foreach (var kv in stock)
            {
                var (name, bal) = kv.Value;
                iss.TryGetValue(kv.Key, out var q);
                decimal avg = q.Q90 / LookbackDays;
                if (bal > 0) stocked++;
                if (q.Q90 > 0) moving++;

                if (bal <= 0 && q.Q90 > 0)
                {
                    outOfStock++;
                    stockOuts.Add(new WallStockItem { Code = kv.Key, Name = name, AvgDaily = Math.Round(avg, 1) });
                }
                else if (bal > 0 && q.Q90 == 0) idle++;
                else if (bal > 0 && avg > 0)
                {
                    var days = bal / avg;
                    if (days <= HighRiskDays) urgent++;
                    else if (days <= MediumRiskDays) medium++;
                }
            }
            stockOuts = stockOuts.OrderByDescending(x => x.AvgDaily).ToList();

            decimal issued30 = iss.Values.Sum(x => x.L30), issuedPrev30 = iss.Values.Sum(x => x.P30);
            decimal? change = issuedPrev30 > 0 ? Math.Round((issued30 - issuedPrev30) / issuedPrev30 * 100m, 1) : (decimal?)null;

            // ---------------- requirement / PO readiness ----------------
            decimal Avail(string code) => stock.TryGetValue(code, out var s) ? Math.Max(0m, s.Bal) : 0m;

            var perItem = lines.GroupBy(l => l.Code, StringComparer.OrdinalIgnoreCase).ToDictionary(
                g => g.Key,
                g => new
                {
                    Total = g.Sum(x => x.ToBeIssue),
                    Supplier = g.Select(x => x.Supplier).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "",
                    Desc = g.Select(x => x.Desc).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? g.Key
                }, StringComparer.OrdinalIgnoreCase);

            string ItemName(string code) => stock.TryGetValue(code, out var s) && !string.IsNullOrWhiteSpace(s.Name) ? s.Name : perItem[code].Desc;

            var shortItems = perItem
                .Where(kv => kv.Value.Total > Avail(kv.Key))
                .Select(kv => new WallShortItem
                {
                    Code = kv.Key,
                    Name = ItemName(kv.Key),
                    ShortQty = Math.Round(kv.Value.Total - Avail(kv.Key), 0),
                    Supplier = kv.Value.Supplier
                })
                .OrderByDescending(x => x.ShortQty).ToList();
            var shortSet = new HashSet<string>(shortItems.Select(s => s.Code), StringComparer.OrdinalIgnoreCase);

            var pos = new List<WallPoRow>();
            foreach (var g in lines.GroupBy(l => (l.Po, l.Style, l.Colour)))
            {
                var items = g.Select(x => x.Code).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                int open = items.Count;
                int shortN = items.Count(c => shortSet.Contains(c));
                var blocked = items.Where(c => Avail(c) <= 0).ToList();
                pos.Add(new WallPoRow
                {
                    Po = g.Key.Po,
                    Style = g.Key.Style,
                    Colour = g.Key.Colour,
                    Buyer = g.First().Buy,
                    OpenLines = open,
                    ShortLines = shortN,
                    BlockedLines = blocked.Count,
                    ReadyPercent = open == 0 ? 100 : (int)Math.Round((open - shortN) * 100.0 / open),
                    State = blocked.Count > 0 ? "Blocked" : shortN > 0 ? "Partial" : "Ready",
                    Waiting = string.Join(", ", blocked.Take(2).Select(ItemName))
                });
            }
            int ready = pos.Count(p => p.State == "Ready");
            int partial = pos.Count(p => p.State == "Partial");
            int blockedPo = pos.Count(p => p.State == "Blocked");
            int readyPct = pos.Count == 0 ? 100 : (int)Math.Round(ready * 100.0 / pos.Count);

            var worst = pos.Where(p => p.State != "Ready")
                .OrderByDescending(p => p.BlockedLines).ThenBy(p => p.ReadyPercent).Take(TopN).ToList();
            var readyList = pos.Where(p => p.State == "Ready").OrderByDescending(p => p.OpenLines).Take(TopN).ToList();
            var blockedList = pos.Where(p => p.State == "Blocked").OrderByDescending(p => p.BlockedLines).Take(TopN).ToList();

            var suppliers = shortItems
                .GroupBy(s => string.IsNullOrWhiteSpace(s.Supplier) ? "Supplier not set" : s.Supplier)
                .Select(g => new WallSupplier { Supplier = g.Key, ShortItems = g.Count(), ShortQty = g.Sum(x => x.ShortQty) })
                .OrderByDescending(x => x.ShortItems).ThenByDescending(x => x.ShortQty).Take(5).ToList();

            // ---------------- today's issues ----------------
            var prodRows = issuedRows.Where(r => string.Equals(r.Type, "Production", StringComparison.OrdinalIgnoreCase)).ToList();
            decimal issuedTodayQty = issuedRows.Sum(r => r.Qty);
            int vouchersToday = issuedRows.Sum(r => r.Vouchers);
            int interToday = issuedRows.Where(r => string.Equals(r.Type, "InterFactory", StringComparison.OrdinalIgnoreCase)).Sum(r => r.Vouchers);

            // ---------------- health score (MD) ----------------
            decimal mv = Math.Max(1, moving);
            decimal penalty =
                Math.Min(40m, outOfStock / mv * 300m) +
                Math.Min(20m, urgent / mv * 150m) +
                Math.Min(15m, medium / mv * 50m) +
                Math.Min(15m, (stocked == 0 ? 0m : idle / (decimal)stocked) * 40m) +
                Math.Min(10m, (perItem.Count == 0 ? 0m : shortItems.Count / (decimal)perItem.Count) * 50m);
            int score = (int)Math.Max(0, Math.Min(100, Math.Round(100m - penalty)));
            int idlePct = stocked == 0 ? 0 : (int)Math.Round(idle * 100.0 / stocked);

            // ================= STORES =================
            var st = d.Stores;
            st.ReceivedToday = recvToday; st.ReceiptsToday = recvCount; st.Received7Days = recv7;
            st.IssuedTodayQty = issuedTodayQty; st.IssueVouchersToday = vouchersToday;
            st.OutOfStockCount = outOfStock; st.Reorder15Count = urgent;
            st.PutAwayPending = notStored; st.HoldRejectLots = holdReject;
            st.StockOuts = stockOuts.Take(TopN).ToList();
            st.Status = outOfStock >= 3 ? "bad" : (outOfStock > 0 || urgent > 0 || notStored > 0) ? "warn" : "good";
            if (outOfStock > 0)
                st.Decisions.Add(new WallDecision { Tone = "bad", Text = $"Raise urgent purchase for {outOfStock} out-of-stock item{S(outOfStock)}" + (stockOuts.Count > 0 ? $" - start with {stockOuts[0].Name}" : "") });
            if (urgent > 0)
                st.Decisions.Add(new WallDecision { Tone = "warn", Text = $"Plan reorder: {urgent} item{S(urgent)} will run out within {HighRiskDays} days" });
            if (notStored > 0)
                st.Decisions.Add(new WallDecision { Tone = "warn", Text = $"Put away {notStored} received lot{S(notStored)} not yet in a rack" });
            if (holdReject > 0)
                st.Decisions.Add(new WallDecision { Tone = "warn", Text = $"Resolve {holdReject} lot{S(holdReject)} sitting on Hold / Reject racks" });
            if (st.Decisions.Count == 0)
                st.Decisions.Add(new WallDecision { Tone = "good", Text = "Stores on track - no urgent actions" });

            // ================= MD ROOM =================
            var md = d.Md;
            md.HealthScore = score;
            md.HealthLabel = score >= 80 ? "Healthy" : score >= 60 ? "Watch" : "At Risk";
            md.Status = score >= 80 ? "good" : score >= 60 ? "warn" : "bad";
            md.ShortageItems = shortItems.Count; md.ShortageQty = shortItems.Sum(s => s.ShortQty);
            md.PoReadyPercent = readyPct; md.BlockedPoCount = blockedPo;
            md.Issued30 = issued30; md.IssuedPrev30 = issuedPrev30; md.DemandChangePercent = change;
            md.IdleItems = idle; md.IdlePercent = idlePct;
            md.TopShortages = shortItems.Take(TopN).ToList();
            if (blockedPo > 0)
                md.Decisions.Add(new WallDecision { Tone = "bad", Text = $"{blockedPo} PO/style{S(blockedPo)} cannot be issued - a required item has zero stock" });
            if (shortItems.Count > 0)
                md.Decisions.Add(new WallDecision { Tone = "warn", Text = $"{shortItems.Count} item{S(shortItems.Count)} short against open requirement ({md.ShortageQty:N0} units) - approve purchasing" });
            if (change.HasValue && change.Value >= 15)
                md.Decisions.Add(new WallDecision { Tone = "warn", Text = $"Issuance up {change.Value:N0}% vs previous 30 days - confirm supplier lead times" });
            else if (change.HasValue && change.Value <= -15)
                md.Decisions.Add(new WallDecision { Tone = "info", Text = $"Issuance down {Math.Abs(change.Value):N0}% vs previous 30 days - check order book" });
            if (idlePct >= 20)
                md.Decisions.Add(new WallDecision { Tone = "warn", Text = $"{idlePct}% of stocked lines idle for {LookbackDays}+ days - decide transfer or write-off" });
            if (md.Decisions.Count == 0)
                md.Decisions.Add(new WallDecision { Tone = "good", Text = "Accessories position is healthy - no decisions pending" });

            // ================= MERCHANDISING =================
            var me = d.Merch;
            me.OpenPoCount = pos.Count; me.ReadyPoCount = ready; me.PartialPoCount = partial; me.BlockedPoCount = blockedPo;
            me.PoReadyPercent = readyPct; me.WorstPos = worst; me.ChaseSuppliers = suppliers;
            me.Status = pos.Count == 0 ? "good" : (blockedPo * 100.0 / pos.Count >= 30) ? "bad" : (blockedPo + partial > 0) ? "warn" : "good";
            if (blockedPo > 0)
                me.Decisions.Add(new WallDecision { Tone = "bad", Text = $"Expedite {blockedPo} blocked PO/style{S(blockedPo)} before cutting is affected" });
            foreach (var sp in suppliers.Take(2))
                me.Decisions.Add(new WallDecision { Tone = "warn", Text = $"Chase {sp.Supplier}: {sp.ShortItems} short item{S(sp.ShortItems)} ({sp.ShortQty:N0} units)" });
            if (me.Decisions.Count == 0)
                me.Decisions.Add(new WallDecision { Tone = "good", Text = pos.Count == 0 ? "No open requirement uploaded" : "All open POs fully covered by stock" });

            // ================= CUTTING / PRODUCTION =================
            var cu = d.Cutting;
            cu.ReadyCount = ready; cu.PartialCount = partial; cu.BlockedCount = blockedPo;
            cu.IssuedTodayQty = issuedTodayQty; cu.IssueVouchersToday = vouchersToday; cu.InterFactoryToday = interToday;
            cu.ReadyToIssue = readyList; cu.Blocked = blockedList;
            cu.LinesToday = prodRows.GroupBy(r => r.Line)
                .Select(g => new WallLine { Line = g.Key, Qty = g.Sum(x => x.Qty), Vouchers = g.Sum(x => x.Vouchers) })
                .OrderByDescending(x => x.Qty).Take(TopN).ToList();
            cu.Status = blockedPo > 0 && ready == 0 ? "bad" : blockedPo > 0 ? "warn" : "good";
            if (ready > 0)
                cu.Decisions.Add(new WallDecision { Tone = "good", Text = $"{ready} PO/style{S(ready)} fully covered - clear to issue accessories" });
            if (blockedPo > 0)
                cu.Decisions.Add(new WallDecision { Tone = "bad", Text = $"{blockedPo} PO/style{S(blockedPo)} blocked" + (blockedList.Count > 0 && blockedList[0].Waiting != "" ? $" - waiting for {blockedList[0].Waiting}" : "") });
            if (partial > 0)
                cu.Decisions.Add(new WallDecision { Tone = "warn", Text = $"{partial} PO/style{S(partial)} can start but some trims are short" });
            if (cu.Decisions.Count == 0)
                cu.Decisions.Add(new WallDecision { Tone = "info", Text = "No open requirement to issue against" });

            // ================= EXTRA KPIs =================
            var ex = d.Extra;
            ex.StockedItems = stocked; ex.MovingItems = moving;
            ex.Trend = Try(d, "7-day trend", () => LoadTrend(con, today), new List<WallDay>());
            ex.AgedDays = AgedDays;
            var (aged, agedLots) = Try(d, "Aged stock", () => LoadAged(con, today), (new List<WallAgedItem>(), 0));
            ex.AgedLots = agedLots;
            ex.AgedItems = aged.Count;
            ex.AgedQty = aged.Sum(a => a.Qty);
            ex.TopAged = aged.OrderByDescending(a => a.Qty).Take(5).ToList();
            ex.Buyers = pos
                .GroupBy(p => string.IsNullOrWhiteSpace(p.Buyer) ? "Buyer not set" : p.Buyer.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => new WallBuyer
                {
                    Buyer = g.Key,
                    Open = g.Count(),
                    Ready = g.Count(p => p.State == "Ready"),
                    Partial = g.Count(p => p.State == "Partial"),
                    Blocked = g.Count(p => p.State == "Blocked"),
                    ReadyPercent = (int)Math.Round(g.Count(p => p.State == "Ready") * 100.0 / g.Count())
                })
                .OrderByDescending(b => b.Blocked).ThenByDescending(b => b.Open).Take(5).ToList();
            if (ex.AgedItems > 0)
            {
                md.Decisions.RemoveAll(x => x.Tone == "good"); // drop "no decisions pending"
                md.Decisions.Add(new WallDecision { Tone = "info", Text = $"{ex.AgedItems} item{S(ex.AgedItems)} still in stock from lots older than {AgedDays} days - review for use or transfer" });
            }

            return d;
        }

        private static string S(int n) => n == 1 ? "" : "s";

        // ================= data loaders =================
        private static decimal Dec(object v) =>
            v == null || v == DBNull.Value ? 0m : (decimal.TryParse(v.ToString(), out var x) ? x : 0m);

        // Same stock rule the Accessories Inventory / AI Decision screens use.
        private Dictionary<string, (string Name, decimal Bal)> LoadStock(SqlConnection con)
        {
            const string sql = @"
                SELECT d.ItemCode, MAX(d.ItemName) AS ItemName,
                    SUM(CASE WHEN d.SequenceNumber LIKE '%-%' THEN 0
                             WHEN ISNULL(loc.RackName,'') IN ('Hold','Reject') THEN 0
                             ELSE ISNULL(TRY_CONVERT(DECIMAL(18,2), d.UpdateQty), d.Qty) END) AS BaseQty,
                    SUM(ISNULL(TRY_CONVERT(DECIMAL(18,2), d.IssuQty), 0)) AS IssuQty
                FROM AccessoriesDetails d
                LEFT JOIN Location loc ON d.LocationRefNo = loc.SequenceNumber
                GROUP BY d.ItemCode;";
            var r = new Dictionary<string, (string, decimal)>(StringComparer.OrdinalIgnoreCase);
            using var cmd = new SqlCommand(sql, con);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                var code = (rd["ItemCode"] as string)?.Trim();
                if (string.IsNullOrWhiteSpace(code)) continue;
                r[code] = (rd["ItemName"] as string ?? code, Dec(rd["BaseQty"]) - Dec(rd["IssuQty"]));
            }
            return r;
        }

        private Dictionary<string, (decimal Q90, decimal L30, decimal P30)> LoadIssuance(SqlConnection con)
        {
            const string sql = @"
                SELECT d.ItemCode,
                    SUM(CASE WHEN h.IssueDate >= DATEADD(day, -@Lookback, GETDATE()) THEN ISNULL(TRY_CONVERT(DECIMAL(18,2), d.IssuQty), 0) ELSE 0 END) AS Qty90,
                    SUM(CASE WHEN h.IssueDate >= DATEADD(day, -@Trend, GETDATE()) THEN ISNULL(TRY_CONVERT(DECIMAL(18,2), d.IssuQty), 0) ELSE 0 END) AS Last30,
                    SUM(CASE WHEN h.IssueDate >= DATEADD(day, -(2*@Trend), GETDATE())
                              AND h.IssueDate < DATEADD(day, -@Trend, GETDATE()) THEN ISNULL(TRY_CONVERT(DECIMAL(18,2), d.IssuQty), 0) ELSE 0 END) AS Prev30
                FROM AccessoriesIssuingDetails d
                INNER JOIN AccessoriesIssuingHeaders h ON d.HeaderId = h.Id
                GROUP BY d.ItemCode;";
            var r = new Dictionary<string, (decimal, decimal, decimal)>(StringComparer.OrdinalIgnoreCase);
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Lookback", LookbackDays);
            cmd.Parameters.AddWithValue("@Trend", TrendWindowDays);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                var code = (rd["ItemCode"] as string)?.Trim();
                if (string.IsNullOrWhiteSpace(code)) continue;
                r[code] = (Dec(rd["Qty90"]), Dec(rd["Last30"]), Dec(rd["Prev30"]));
            }
            return r;
        }

        // Open requirement lines (still to be issued) with their PO / Style / Colour.
        private List<ReqLine> LoadRequirements(SqlConnection con)
        {
            const string sql = @"
                SELECT m.PONumber, m.Style, m.Colour, m.Buy,
                       d.ItemCode, d.MaterialDescription, d.Supplier, ISNULL(d.ToBeIssue, 0) AS ToBeIssue
                FROM MaterialRequirementDetails d
                INNER JOIN MaterialRequirementMasters m ON d.MasterId = m.Id
                WHERE d.ItemCode IS NOT NULL AND d.ItemCode <> '' AND ISNULL(d.ToBeIssue, 0) > 0;";
            var r = new List<ReqLine>();
            using var cmd = new SqlCommand(sql, con);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                r.Add(new ReqLine
                {
                    Po = rd["PONumber"] as string ?? "",
                    Style = rd["Style"] as string ?? "",
                    Colour = rd["Colour"] as string ?? "",
                    Buy = rd["Buy"] as string ?? "",
                    Code = ((rd["ItemCode"] as string) ?? "").Trim(),
                    Desc = rd["MaterialDescription"] as string ?? "",
                    Supplier = rd["Supplier"] as string ?? "",
                    ToBeIssue = Dec(rd["ToBeIssue"])
                });
            }
            return r;
        }

        private (decimal Today, int Receipts, decimal Seven) LoadReceipts(SqlConnection con, DateTime today)
        {
            const string sql = @"
                SELECT
                    SUM(CASE WHEN h.InvoiceDate >= @Today THEN ISNULL(d.Qty, 0) ELSE 0 END) AS QtyToday,
                    COUNT(DISTINCT CASE WHEN h.InvoiceDate >= @Today THEN h.Id END) AS ReceiptsToday,
                    SUM(ISNULL(d.Qty, 0)) AS Qty7
                FROM AccessoriesDetails d
                INNER JOIN AccessoriesHeaders h ON d.HeaderId = h.Id
                WHERE h.InvoiceDate >= @From7 AND d.SequenceNumber NOT LIKE '%-%';";
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Today", today);
            cmd.Parameters.AddWithValue("@From7", today.AddDays(-6));
            using var rd = cmd.ExecuteReader();
            if (!rd.Read()) return (0, 0, 0);
            return (Dec(rd["QtyToday"]), (int)Dec(rd["ReceiptsToday"]), Dec(rd["Qty7"]));
        }

        // Lots with stock but no rack, and lots sitting on Hold / Reject.
        private (int NotStored, int HoldReject) LoadPutAway(SqlConnection con)
        {
            const string sql = @"
                SELECT
                    SUM(CASE WHEN x.Bal > 0 AND (x.LocationRefNo IS NULL OR x.LocationRefNo = '') THEN 1 ELSE 0 END) AS NotStored,
                    SUM(CASE WHEN x.Bal > 0 AND ISNULL(loc.RackName,'') IN ('Hold','Reject') THEN 1 ELSE 0 END) AS HoldReject
                FROM (
                    SELECT d.LocationRefNo,
                           ISNULL(TRY_CONVERT(DECIMAL(18,2), d.UpdateQty), d.Qty) - ISNULL(TRY_CONVERT(DECIMAL(18,2), d.IssuQty), 0) AS Bal
                    FROM AccessoriesDetails d
                    WHERE d.SequenceNumber NOT LIKE '%-%'
                ) x
                LEFT JOIN Location loc ON x.LocationRefNo = loc.SequenceNumber;";
            using var cmd = new SqlCommand(sql, con);
            using var rd = cmd.ExecuteReader();
            if (!rd.Read()) return (0, 0);
            return ((int)Dec(rd["NotStored"]), (int)Dec(rd["HoldReject"]));
        }

        // Received vs issued quantity per day for the last 7 days (oldest first).
        private List<WallDay> LoadTrend(SqlConnection con, DateTime today)
        {
            var from = today.AddDays(-6);
            var days = Enumerable.Range(0, 7).Select(i => new WallDay { Date = from.AddDays(i) }).ToList();
            var byDate = days.ToDictionary(x => x.Date);

            const string recvSql = @"
                SELECT CAST(h.InvoiceDate AS date) AS D, SUM(ISNULL(d.Qty, 0)) AS Qty
                FROM AccessoriesDetails d
                INNER JOIN AccessoriesHeaders h ON d.HeaderId = h.Id
                WHERE h.InvoiceDate >= @From AND d.SequenceNumber NOT LIKE '%-%'
                GROUP BY CAST(h.InvoiceDate AS date);";
            using (var cmd = new SqlCommand(recvSql, con))
            {
                cmd.Parameters.AddWithValue("@From", from);
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                    if (rd["D"] is DateTime dt && byDate.TryGetValue(dt.Date, out var day)) day.Received = Dec(rd["Qty"]);
            }

            const string issSql = @"
                SELECT CAST(ISNULL(h.IssueDate, h.CreatedDate) AS date) AS D,
                       SUM(ISNULL(TRY_CONVERT(DECIMAL(18,2), d.IssuQty), 0)) AS Qty
                FROM AccessoriesIssuingHeaders h
                INNER JOIN AccessoriesIssuingDetails d ON d.HeaderId = h.Id
                WHERE ISNULL(h.IssueDate, h.CreatedDate) >= @From
                GROUP BY CAST(ISNULL(h.IssueDate, h.CreatedDate) AS date);";
            using (var cmd = new SqlCommand(issSql, con))
            {
                cmd.Parameters.AddWithValue("@From", from);
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                    if (rd["D"] is DateTime dt && byDate.TryGetValue(dt.Date, out var day)) day.Issued = Dec(rd["Qty"]);
            }
            return days;
        }

        // Items still holding stock in lots received more than AgedDays ago
        // (same lot-balance rule as the put-away query).
        private (List<WallAgedItem> Items, int Lots) LoadAged(SqlConnection con, DateTime today)
        {
            const string sql = @"
                SELECT x.ItemCode, MAX(x.ItemName) AS ItemName, COUNT(*) AS Lots,
                       SUM(x.Bal) AS Qty, MAX(DATEDIFF(day, x.InvoiceDate, @Today)) AS OldestDays
                FROM (
                    SELECT d.ItemCode, d.ItemName, h.InvoiceDate,
                           ISNULL(TRY_CONVERT(DECIMAL(18,2), d.UpdateQty), d.Qty) - ISNULL(TRY_CONVERT(DECIMAL(18,2), d.IssuQty), 0) AS Bal
                    FROM AccessoriesDetails d
                    INNER JOIN AccessoriesHeaders h ON d.HeaderId = h.Id
                    LEFT JOIN Location loc ON d.LocationRefNo = loc.SequenceNumber
                    WHERE d.SequenceNumber NOT LIKE '%-%'
                      AND ISNULL(loc.RackName,'') NOT IN ('Hold','Reject')
                      AND h.InvoiceDate < @Cut
                ) x
                WHERE x.Bal > 0
                GROUP BY x.ItemCode;";
            var items = new List<WallAgedItem>();
            int lots = 0;
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Today", today);
            cmd.Parameters.AddWithValue("@Cut", today.AddDays(-AgedDays));
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                var code = (rd["ItemCode"] as string)?.Trim();
                if (string.IsNullOrWhiteSpace(code)) continue;
                lots += (int)Dec(rd["Lots"]);
                items.Add(new WallAgedItem
                {
                    Code = code,
                    Name = rd["ItemName"] as string ?? code,
                    Qty = Math.Round(Dec(rd["Qty"]), 0),
                    OldestDays = (int)Dec(rd["OldestDays"])
                });
            }
            return (items, lots);
        }

        private List<(string Type, string Line, int Vouchers, decimal Qty)> LoadIssuedToday(SqlConnection con, DateTime today)
        {
            const string sql = @"
                SELECT ISNULL(h.IssueType, '') AS IssueType,
                       ISNULL(NULLIF(h.LineNumber, ''), 'No line') AS LineNo,
                       COUNT(DISTINCT h.Id) AS Vouchers,
                       SUM(ISNULL(TRY_CONVERT(DECIMAL(18,2), d.IssuQty), 0)) AS Qty
                FROM AccessoriesIssuingHeaders h
                LEFT JOIN AccessoriesIssuingDetails d ON d.HeaderId = h.Id
                WHERE ISNULL(h.IssueDate, h.CreatedDate) >= @Today
                GROUP BY h.IssueType, h.LineNumber;";
            var r = new List<(string, string, int, decimal)>();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Today", today);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
                r.Add((rd["IssueType"] as string ?? "", rd["LineNo"] as string ?? "", (int)Dec(rd["Vouchers"]), Dec(rd["Qty"])));
            return r;
        }
    }
}
