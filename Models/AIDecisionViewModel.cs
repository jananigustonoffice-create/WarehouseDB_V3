using System;
using System.Collections.Generic;

namespace StoresManagementSystem.Models
{
    // Rule-based decision-support insights computed from real transactional
    // data (stock, issuance history, open requirements) - not a trained ML
    // model. "AI" here means automated analysis/ranking of the current data,
    // not a prediction from a trained model.
    public class AIDecisionViewModel
    {
        public DateTime GeneratedOn { get; set; } = DateTime.Now;
        public InventoryInsights Fabric { get; set; } = new InventoryInsights();
        public InventoryInsights Accessories { get; set; } = new InventoryInsights();
    }

    public class InventoryInsights
    {
        public List<ReorderRiskItem> ReorderRisk { get; set; } = new List<ReorderRiskItem>();
        public List<SlowMovingItem> SlowMoving { get; set; } = new List<SlowMovingItem>();
        public List<DemandTrendItem> DemandTrend { get; set; } = new List<DemandTrendItem>();
        public List<ExcessGapItem> ExcessGap { get; set; } = new List<ExcessGapItem>();
    }

    // Items likely to run out soon, based on current stock vs. the actual
    // issuance rate over the last 90 days.
    public class ReorderRiskItem
    {
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public decimal BalanceQty { get; set; }
        public decimal AvgDailyConsumption { get; set; }
        public decimal? DaysOfCover { get; set; }

        // "Critical", "High", "Medium"
        public string RiskLevel { get; set; }
    }

    // Stock sitting with no movement for a long time - capital stuck in
    // unused inventory.
    public class SlowMovingItem
    {
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public decimal BalanceQty { get; set; }
        public DateTime? LastIssueDate { get; set; }
        public int? DaysSinceLastIssue { get; set; }
    }

    // Consumption over the last 30 days vs. the 30 days before that.
    public class DemandTrendItem
    {
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public decimal Last30 { get; set; }
        public decimal Prev30 { get; set; }
        public decimal? ChangePercent { get; set; }

        // "Up", "Down", "Flat", "New", "Stopped"
        public string Trend { get; set; }
    }

    // Current stock compared against open requirement pulled from MRN /
    // Material Requirement data already tracked elsewhere in the system.
    public class ExcessGapItem
    {
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public decimal BalanceQty { get; set; }
        public decimal OpenRequirement { get; set; }
        public decimal Gap { get; set; }

        // "Excess", "Shortage", "Balanced"
        public string GapType { get; set; }
    }
}
