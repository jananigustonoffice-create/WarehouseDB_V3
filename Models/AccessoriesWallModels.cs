using System;
using System.Collections.Generic;

namespace StoresManagementSystem.Models
{
    // Data behind the Accessories Wall Display (/AccessoriesWall).
    // Everything is rule-based and computed live from existing tables.
    public class WallData
    {
        public DateTime GeneratedOn { get; set; } = DateTime.Now;

        // Names of data sections that failed to load (screen keeps working
        // with the rest and shows a "partial data" notice).
        public List<string> Unavailable { get; set; } = new List<string>();

        public WallStores Stores { get; set; } = new WallStores();
        public WallMd Md { get; set; } = new WallMd();
        public WallMerch Merch { get; set; } = new WallMerch();
        public WallCutting Cutting { get; set; } = new WallCutting();
        public WallExtra Extra { get; set; } = new WallExtra();
    }

    // Extra KPIs for the simplified default rotation.
    public class WallExtra
    {
        // Last 7 days, oldest first.
        public List<WallDay> Trend { get; set; } = new List<WallDay>();
        // Lots still holding stock that were received more than AgedDays ago.
        public int AgedDays { get; set; }
        public int AgedLots { get; set; }
        public int AgedItems { get; set; }
        public decimal AgedQty { get; set; }
        public List<WallAgedItem> TopAged { get; set; } = new List<WallAgedItem>();
        // Item codes with stock on hand / issued in the last 90 days.
        public int StockedItems { get; set; }
        public int MovingItems { get; set; }
        // PO readiness grouped by buyer.
        public List<WallBuyer> Buyers { get; set; } = new List<WallBuyer>();
    }

    public class WallDay
    {
        public DateTime Date { get; set; }
        public decimal Received { get; set; }
        public decimal Issued { get; set; }
    }

    public class WallAgedItem
    {
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public decimal Qty { get; set; }
        public int OldestDays { get; set; }
    }

    public class WallBuyer
    {
        public string Buyer { get; set; } = "";
        public int Open { get; set; }
        public int Ready { get; set; }
        public int Partial { get; set; }
        public int Blocked { get; set; }
        public int ReadyPercent { get; set; }
    }

    // Tone: "bad" (act now), "warn" (watch), "good", "info"
    public class WallDecision
    {
        public string Tone { get; set; } = "info";
        public string Text { get; set; } = "";
    }

    // "good", "warn", "bad"
    public class WallStores
    {
        public string Status { get; set; } = "good";
        public decimal ReceivedToday { get; set; }
        public int ReceiptsToday { get; set; }
        public decimal Received7Days { get; set; }
        public decimal IssuedTodayQty { get; set; }
        public int IssueVouchersToday { get; set; }
        public int OutOfStockCount { get; set; }
        public int Reorder15Count { get; set; }
        public int PutAwayPending { get; set; }
        public int HoldRejectLots { get; set; }
        public List<WallStockItem> StockOuts { get; set; } = new List<WallStockItem>();
        public List<WallDecision> Decisions { get; set; } = new List<WallDecision>();
    }

    public class WallMd
    {
        public string Status { get; set; } = "good";
        public int HealthScore { get; set; } = 100;
        public string HealthLabel { get; set; } = "Healthy";
        public int ShortageItems { get; set; }
        public decimal ShortageQty { get; set; }
        public int PoReadyPercent { get; set; }
        public int BlockedPoCount { get; set; }
        public decimal Issued30 { get; set; }
        public decimal IssuedPrev30 { get; set; }
        public decimal? DemandChangePercent { get; set; }
        public int IdleItems { get; set; }
        public int IdlePercent { get; set; }
        public List<WallShortItem> TopShortages { get; set; } = new List<WallShortItem>();
        public List<WallDecision> Decisions { get; set; } = new List<WallDecision>();
    }

    public class WallMerch
    {
        public string Status { get; set; } = "good";
        public int OpenPoCount { get; set; }
        public int ReadyPoCount { get; set; }
        public int PartialPoCount { get; set; }
        public int BlockedPoCount { get; set; }
        public int PoReadyPercent { get; set; }
        public List<WallPoRow> WorstPos { get; set; } = new List<WallPoRow>();
        public List<WallSupplier> ChaseSuppliers { get; set; } = new List<WallSupplier>();
        public List<WallDecision> Decisions { get; set; } = new List<WallDecision>();
    }

    public class WallCutting
    {
        public string Status { get; set; } = "good";
        public int ReadyCount { get; set; }
        public int PartialCount { get; set; }
        public int BlockedCount { get; set; }
        public decimal IssuedTodayQty { get; set; }
        public int IssueVouchersToday { get; set; }
        public int InterFactoryToday { get; set; }
        public List<WallPoRow> ReadyToIssue { get; set; } = new List<WallPoRow>();
        public List<WallPoRow> Blocked { get; set; } = new List<WallPoRow>();
        public List<WallLine> LinesToday { get; set; } = new List<WallLine>();
        public List<WallDecision> Decisions { get; set; } = new List<WallDecision>();
    }

    public class WallStockItem
    {
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public decimal AvgDaily { get; set; }
    }

    public class WallShortItem
    {
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public decimal ShortQty { get; set; }
        public string Supplier { get; set; } = "";
    }

    // One PO + Style + Colour from the material requirement.
    public class WallPoRow
    {
        public string Po { get; set; } = "";
        public string Style { get; set; } = "";
        public string Colour { get; set; } = "";
        public string Buyer { get; set; } = "";
        public int OpenLines { get; set; }
        public int ShortLines { get; set; }
        public int BlockedLines { get; set; }
        public int ReadyPercent { get; set; }
        // "Ready", "Partial", "Blocked"
        public string State { get; set; } = "Ready";
        // Names of the zero-stock items holding this PO back (max 2).
        public string Waiting { get; set; } = "";
    }

    public class WallSupplier
    {
        public string Supplier { get; set; } = "";
        public int ShortItems { get; set; }
        public decimal ShortQty { get; set; }
    }

    public class WallLine
    {
        public string Line { get; set; } = "";
        public decimal Qty { get; set; }
        public int Vouchers { get; set; }
    }
}
