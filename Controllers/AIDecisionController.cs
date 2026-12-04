using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using StoresManagementSystem.Models;

namespace StoresManagementSystem.Controllers
{
    // AI-Based Decision screen: rule-based analytics computed live from the
    // system's own transactional data (no external ML model / infra). Gives
    // management four decision-support views per item type (Fabric /
    // Accessories): reorder / stock-out risk, slow-moving stock, demand
    // trend, and stock vs. open-requirement gap.
    public class AIDecisionController : Controller
    {
        private const int LookbackDays = 90;
        private const int TrendWindowDays = 30;
        private const int HighRiskDays = 15;
        private const int MediumRiskDays = 30;
        private const int ListCap = 150;

        private readonly string _cs;

        public AIDecisionController(IConfiguration configuration)
        {
            _cs = configuration.GetConnectionString("DefaultConnection");
        }

        public IActionResult Index()
        {
            using var con = new SqlConnection(_cs);
            con.Open();

            var fabricStock = LoadFabricStock(con);
            var fabricIssuance = LoadFabricIssuance(con);
            var fabricRequirement = LoadFabricRequirement(con);

            var accStock = LoadAccessoriesStock(con);
            var accIssuance = LoadAccessoriesIssuance(con);
            var accRequirement = LoadAccessoriesRequirement(con);

            var model = new AIDecisionViewModel
            {
                Fabric = BuildInsights(fabricStock, fabricIssuance, fabricRequirement),
                Accessories = BuildInsights(accStock, accIssuance, accRequirement)
            };

            return View(model);
        }

        // ==================================================================
        // Shared aggregation records
        // ==================================================================
        private class StockAgg
        {
            public string ItemName;
            public decimal BalanceQty;
        }

        private class IssuanceAgg
        {
            public decimal Qty90;
            public decimal Last30;
            public decimal Prev30;
            public DateTime? LastIssueDate;
        }

        // ==================================================================
        // FABRIC data
        // ==================================================================
        private Dictionary<string, StockAgg> LoadFabricStock(SqlConnection con)
        {
            const string sql = @"
                SELECT
                    IM.ItemCode,
                    MAX(IM.ItemName) AS ItemName,
                    -- Every roll counts, split rolls included: a split moves qty off
                    -- the parent's QtyMTS (or closes it), so parent + split rolls add
                    -- up to what was received.
                    SUM(ISNULL(IID.QtyMTS,0)) AS TotalQty,
                    SUM(ISNULL(TRY_CONVERT(DECIMAL(18,2), IID.IssueQty), 0)) AS IssueQty,
                    SUM(ISNULL(TRY_CONVERT(DECIMAL(18,2), IID.ReturnQty), 0)) AS ReturnQty
                FROM InvoiceItemDetails IID
                INNER JOIN ItemMaster IM ON IID.ItemID = IM.ItemID
                GROUP BY IM.ItemCode;";

            var result = new Dictionary<string, StockAgg>(StringComparer.OrdinalIgnoreCase);
            using var cmd = new SqlCommand(sql, con);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                var itemCode = rd["ItemCode"] as string;
                if (string.IsNullOrWhiteSpace(itemCode)) continue;

                var total = ToDecimal(rd["TotalQty"]);
                var issued = ToDecimal(rd["IssueQty"]);
                var returned = ToDecimal(rd["ReturnQty"]);

                result[itemCode.Trim()] = new StockAgg
                {
                    ItemName = rd["ItemName"] as string ?? itemCode,
                    BalanceQty = total - issued + returned
                };
            }
            return result;
        }

        private Dictionary<string, IssuanceAgg> LoadFabricIssuance(SqlConnection con)
        {
            const string sql = @"
                SELECT ItemCode,
                    SUM(CASE WHEN CreatedDate >= DATEADD(day, -@Lookback, GETDATE()) THEN Quantity ELSE 0 END) AS Qty90,
                    SUM(CASE WHEN CreatedDate >= DATEADD(day, -@Trend, GETDATE()) THEN Quantity ELSE 0 END) AS Last30,
                    SUM(CASE WHEN CreatedDate >= DATEADD(day, -(2*@Trend), GETDATE())
                              AND CreatedDate < DATEADD(day, -@Trend, GETDATE()) THEN Quantity ELSE 0 END) AS Prev30,
                    MAX(CreatedDate) AS LastIssueDate
                FROM IssuingDetails
                GROUP BY ItemCode;";

            var result = new Dictionary<string, IssuanceAgg>(StringComparer.OrdinalIgnoreCase);
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Lookback", LookbackDays);
            cmd.Parameters.AddWithValue("@Trend", TrendWindowDays);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                var itemCode = rd["ItemCode"] as string;
                if (string.IsNullOrWhiteSpace(itemCode)) continue;

                result[itemCode.Trim()] = new IssuanceAgg
                {
                    Qty90 = ToDecimal(rd["Qty90"]),
                    Last30 = ToDecimal(rd["Last30"]),
                    Prev30 = ToDecimal(rd["Prev30"]),
                    LastIssueDate = rd["LastIssueDate"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(rd["LastIssueDate"])
                };
            }
            return result;
        }

        private Dictionary<string, (string ItemName, decimal OpenRequirement)> LoadFabricRequirement(SqlConnection con)
        {
            const string sql = @"
                SELECT ItemCode, MAX(ItemName) AS ItemName, SUM(ISNULL(BalanceReceived,0)) AS OpenRequirement
                FROM MRNDetails
                WHERE ItemCode IS NOT NULL AND ItemCode <> ''
                GROUP BY ItemCode
                HAVING SUM(ISNULL(BalanceReceived,0)) <> 0;";

            var result = new Dictionary<string, (string, decimal)>(StringComparer.OrdinalIgnoreCase);
            using var cmd = new SqlCommand(sql, con);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                var itemCode = rd["ItemCode"] as string;
                if (string.IsNullOrWhiteSpace(itemCode)) continue;
                result[itemCode.Trim()] = (rd["ItemName"] as string ?? itemCode, ToDecimal(rd["OpenRequirement"]));
            }
            return result;
        }

        // ==================================================================
        // ACCESSORIES data
        // ==================================================================
        private Dictionary<string, StockAgg> LoadAccessoriesStock(SqlConnection con)
        {
            const string sql = @"
                SELECT
                    d.ItemCode,
                    MAX(d.ItemName) AS ItemName,
                    SUM(CASE WHEN d.SequenceNumber LIKE '%-%' THEN 0
                             WHEN ISNULL(loc.RackName,'') IN ('Hold','Reject') THEN 0
                             ELSE ISNULL(TRY_CONVERT(DECIMAL(18,2), d.UpdateQty), d.Qty) END) AS BaseQty,
                    SUM(ISNULL(TRY_CONVERT(DECIMAL(18,2), d.IssuQty), 0)) AS IssuQty
                FROM AccessoriesDetails d
                LEFT JOIN Location loc ON d.LocationRefNo = loc.SequenceNumber
                GROUP BY d.ItemCode;";

            var result = new Dictionary<string, StockAgg>(StringComparer.OrdinalIgnoreCase);
            using var cmd = new SqlCommand(sql, con);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                var itemCode = rd["ItemCode"] as string;
                if (string.IsNullOrWhiteSpace(itemCode)) continue;

                var baseQty = ToDecimal(rd["BaseQty"]);
                var issued = ToDecimal(rd["IssuQty"]);

                result[itemCode.Trim()] = new StockAgg
                {
                    ItemName = rd["ItemName"] as string ?? itemCode,
                    BalanceQty = baseQty - issued
                };
            }
            return result;
        }

        private Dictionary<string, IssuanceAgg> LoadAccessoriesIssuance(SqlConnection con)
        {
            const string sql = @"
                SELECT d.ItemCode,
                    SUM(CASE WHEN h.IssueDate >= DATEADD(day, -@Lookback, GETDATE()) THEN ISNULL(TRY_CONVERT(DECIMAL(18,2), d.IssuQty), 0) ELSE 0 END) AS Qty90,
                    SUM(CASE WHEN h.IssueDate >= DATEADD(day, -@Trend, GETDATE()) THEN ISNULL(TRY_CONVERT(DECIMAL(18,2), d.IssuQty), 0) ELSE 0 END) AS Last30,
                    SUM(CASE WHEN h.IssueDate >= DATEADD(day, -(2*@Trend), GETDATE())
                              AND h.IssueDate < DATEADD(day, -@Trend, GETDATE()) THEN ISNULL(TRY_CONVERT(DECIMAL(18,2), d.IssuQty), 0) ELSE 0 END) AS Prev30,
                    MAX(h.IssueDate) AS LastIssueDate
                FROM AccessoriesIssuingDetails d
                INNER JOIN AccessoriesIssuingHeaders h ON d.HeaderId = h.Id
                GROUP BY d.ItemCode;";

            var result = new Dictionary<string, IssuanceAgg>(StringComparer.OrdinalIgnoreCase);
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Lookback", LookbackDays);
            cmd.Parameters.AddWithValue("@Trend", TrendWindowDays);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                var itemCode = rd["ItemCode"] as string;
                if (string.IsNullOrWhiteSpace(itemCode)) continue;

                result[itemCode.Trim()] = new IssuanceAgg
                {
                    Qty90 = ToDecimal(rd["Qty90"]),
                    Last30 = ToDecimal(rd["Last30"]),
                    Prev30 = ToDecimal(rd["Prev30"]),
                    LastIssueDate = rd["LastIssueDate"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(rd["LastIssueDate"])
                };
            }
            return result;
        }

        private Dictionary<string, (string ItemName, decimal OpenRequirement)> LoadAccessoriesRequirement(SqlConnection con)
        {
            const string sql = @"
                SELECT ItemCode, SUM(ISNULL(ToBeIssue,0)) AS OpenRequirement
                FROM MaterialRequirementDetails
                WHERE ItemCode IS NOT NULL AND ItemCode <> ''
                GROUP BY ItemCode
                HAVING SUM(ISNULL(ToBeIssue,0)) <> 0;";

            var result = new Dictionary<string, (string, decimal)>(StringComparer.OrdinalIgnoreCase);
            using var cmd = new SqlCommand(sql, con);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                var itemCode = rd["ItemCode"] as string;
                if (string.IsNullOrWhiteSpace(itemCode)) continue;
                result[itemCode.Trim()] = (itemCode, ToDecimal(rd["OpenRequirement"]));
            }
            return result;
        }

        // ==================================================================
        // Insight building (shared between Fabric and Accessories)
        // ==================================================================
        private InventoryInsights BuildInsights(
            Dictionary<string, StockAgg> stock,
            Dictionary<string, IssuanceAgg> issuance,
            Dictionary<string, (string ItemName, decimal OpenRequirement)> requirement)
        {
            var insights = new InventoryInsights();

            // ---- Reorder / stock-out risk + Slow-moving (both read stock) ----
            foreach (var kv in stock)
            {
                var itemCode = kv.Key;
                var s = kv.Value;
                issuance.TryGetValue(itemCode, out var iss);
                decimal qty90 = iss?.Qty90 ?? 0;
                decimal avgDaily = qty90 / LookbackDays;

                string risk = null;
                decimal? daysOfCover = null;

                if (s.BalanceQty <= 0 && qty90 > 0)
                {
                    risk = "Critical";
                }
                else if (avgDaily > 0)
                {
                    daysOfCover = Math.Round(s.BalanceQty / avgDaily, 1);
                    if (daysOfCover <= HighRiskDays) risk = "High";
                    else if (daysOfCover <= MediumRiskDays) risk = "Medium";
                }

                if (risk != null)
                {
                    insights.ReorderRisk.Add(new ReorderRiskItem
                    {
                        ItemCode = itemCode,
                        ItemName = s.ItemName,
                        BalanceQty = s.BalanceQty,
                        AvgDailyConsumption = Math.Round(avgDaily, 2),
                        DaysOfCover = daysOfCover,
                        RiskLevel = risk
                    });
                }

                if (s.BalanceQty > 0 && qty90 == 0)
                {
                    insights.SlowMoving.Add(new SlowMovingItem
                    {
                        ItemCode = itemCode,
                        ItemName = s.ItemName,
                        BalanceQty = s.BalanceQty,
                        LastIssueDate = iss?.LastIssueDate,
                        DaysSinceLastIssue = iss?.LastIssueDate.HasValue == true
                            ? (int)(DateTime.Now - iss.LastIssueDate.Value).TotalDays
                            : (int?)null
                    });
                }
            }

            int RiskOrder(string level) => level == "Critical" ? 0 : level == "High" ? 1 : 2;
            insights.ReorderRisk = insights.ReorderRisk
                .OrderBy(x => RiskOrder(x.RiskLevel))
                .ThenBy(x => x.DaysOfCover ?? -1)
                .Take(ListCap)
                .ToList();

            insights.SlowMoving = insights.SlowMoving
                .OrderByDescending(x => x.BalanceQty)
                .Take(ListCap)
                .ToList();

            // ---- Demand trend (driven by issuance history) ----
            foreach (var kv in issuance)
            {
                var itemCode = kv.Key;
                var iss = kv.Value;
                if (iss.Last30 == 0 && iss.Prev30 == 0) continue;

                string trend;
                decimal? changePercent;
                if (iss.Prev30 == 0)
                {
                    trend = "New";
                    changePercent = null;
                }
                else if (iss.Last30 == 0)
                {
                    trend = "Stopped";
                    changePercent = -100m;
                }
                else
                {
                    var pct = Math.Round((iss.Last30 - iss.Prev30) / iss.Prev30 * 100m, 1);
                    changePercent = pct;
                    trend = pct > 10 ? "Up" : pct < -10 ? "Down" : "Flat";
                }

                stock.TryGetValue(itemCode, out var s);
                insights.DemandTrend.Add(new DemandTrendItem
                {
                    ItemCode = itemCode,
                    ItemName = s?.ItemName ?? itemCode,
                    Last30 = iss.Last30,
                    Prev30 = iss.Prev30,
                    ChangePercent = changePercent,
                    Trend = trend
                });
            }

            insights.DemandTrend = insights.DemandTrend
                .OrderByDescending(x => x.Last30)
                .Take(ListCap)
                .ToList();

            // ---- Excess vs. requirement gap (driven by open requirement) ----
            foreach (var kv in requirement)
            {
                var itemCode = kv.Key;
                var req = kv.Value;
                stock.TryGetValue(itemCode, out var s);
                decimal balance = s?.BalanceQty ?? 0;
                decimal gap = balance - req.OpenRequirement;

                string gapType;
                if (gap < 0) gapType = "Shortage";
                else if (req.OpenRequirement > 0 && balance > req.OpenRequirement * 1.5m) gapType = "Excess";
                else gapType = "Balanced";

                insights.ExcessGap.Add(new ExcessGapItem
                {
                    ItemCode = itemCode,
                    ItemName = s?.ItemName ?? req.ItemName ?? itemCode,
                    BalanceQty = balance,
                    OpenRequirement = req.OpenRequirement,
                    Gap = gap,
                    GapType = gapType
                });
            }

            int GapOrder(string type) => type == "Shortage" ? 0 : type == "Excess" ? 1 : 2;
            insights.ExcessGap = insights.ExcessGap
                .OrderBy(x => GapOrder(x.GapType))
                .ThenByDescending(x => Math.Abs(x.Gap))
                .Take(ListCap)
                .ToList();

            return insights;
        }

        private static decimal ToDecimal(object value)
        {
            if (value == null || value == DBNull.Value) return 0;
            return decimal.TryParse(value.ToString(), out var d) ? d : 0;
        }
    }
}
