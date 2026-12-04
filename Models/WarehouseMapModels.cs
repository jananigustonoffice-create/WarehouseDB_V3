using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace StoresManagementSystem.Models.AccessoriesUnloading
{
    public class MapItem
    {
        public string SequenceNumber { get; set; }   // R Number
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public string PONumber { get; set; }
        public string BatchNo { get; set; }
        public string UOM { get; set; }

        public decimal Qty { get; set; }             // Received qty
        public string UpdateQtyRaw { get; set; }     // nvarchar(50) in DB
        public string IssuQtyRaw { get; set; }       // nvarchar(50) in DB

        private static decimal ParseQty(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return 0m;
            var t = s.Trim().Replace(",", "");
            return decimal.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0m;
        }

        public decimal UpdateQty => ParseQty(UpdateQtyRaw);
        public decimal IssuQty => ParseQty(IssuQtyRaw);

        // How many child barcodes were split off this row (AccessoriesDetails.NoCount).
        public int NoCount { get; set; }

        // Same rule as the Accessories Inventory Status screen (AccessoriesInventory.BaseQty):
        // UpdateQty when it was set, or when the barcode was split (Split stores the
        // parent's remaining qty there, so 0 means fully split off); otherwise the
        // received Qty. Split-off child barcodes are separate rows with their own Qty.
        public decimal BaseQty => UpdateQty > 0 || NoCount > 0 ? UpdateQty : Qty;

        // Returns added back onto this same barcode (no new return barcode).
        public decimal ReturnQty { get; set; }

        public decimal BalanceQty => BaseQty - IssuQty + ReturnQty;
    }

    public class UomTotal
    {
        public string Uom { get; set; }
        public decimal Qty { get; set; }
    }

    public class MapBin
    {
        public string LocationRefNo { get; set; }
        public string WareHouseCode { get; set; }
        public string WareHouseName { get; set; }
        public string RackName { get; set; }
        public string ShellName { get; set; }
        public string BinName { get; set; }

        public List<MapItem> Items { get; set; } = new List<MapItem>();

        public string BinLabel => string.IsNullOrWhiteSpace(BinName) ? LocationRefNo : BinName.Trim();

        public string WareHouseDisplay => string.IsNullOrWhiteSpace(WareHouseCode)
            ? ""
            : string.IsNullOrWhiteSpace(WareHouseName)
                ? WareHouseCode.Trim()
                : $"{WareHouseCode.Trim()} - {WareHouseName.Trim()}";

        public string LocationDisplay
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(WareHouseDisplay)) parts.Add(WareHouseDisplay);
                if (!string.IsNullOrWhiteSpace(RackName)) parts.Add(RackName.Trim());
                if (!string.IsNullOrWhiteSpace(ShellName)) parts.Add(ShellName.Trim());
                if (!string.IsNullOrWhiteSpace(BinName)) parts.Add(BinName.Trim());
                return parts.Count > 0 ? string.Join(" / ", parts) : LocationRefNo;
            }
        }

        // Only lines that still have stock on hand
        public List<MapItem> LiveItems => Items.Where(i => i.BalanceQty > 0m).ToList();

        public int LineCount => LiveItems.Count;
        public bool IsEmpty => LineCount == 0;

        // Same ItemCode can recur under different Sequence Numbers (separate receiving
        // lines), so the map's colour level is based on distinct sequence numbers, not
        // distinct item codes.
        public int SequenceCount => LiveItems.Select(i => i.SequenceNumber).Distinct().Count();

        // Balance grouped per UOM (never mix M2 + PCS + KG)
        public List<UomTotal> UomTotals =>
            LiveItems.GroupBy(i => string.IsNullOrWhiteSpace(i.UOM) ? "-" : i.UOM.Trim())
                     .Select(g => new UomTotal { Uom = g.Key, Qty = g.Sum(x => x.BalanceQty) })
                     .OrderByDescending(x => x.Qty)
                     .ToList();

        // Short caption shown on the tile face, e.g. "1.2k PCS"
        public string TileQty
        {
            get
            {
                var t = UomTotals.FirstOrDefault();
                if (t == null) return "";
                var n = t.Qty >= 1000m
                    ? (t.Qty / 1000m).ToString("0.#") + "k"
                    : t.Qty.ToString("0.##");
                return n + " " + t.Uom;
            }
        }

        // Natural sort: A2 comes before A10
        public string SortKey => NaturalKey(ShellName) + "|" + NaturalKey(BinName);

        public static string NaturalKey(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            return Regex.Replace(s.Trim(), "[0-9]+", m => m.Value.PadLeft(10, '0'));
        }
    }

    public class MapRack
    {
        public string WareHouseCode { get; set; }
        public string WareHouseName { get; set; }
        public string RackName { get; set; }
        public List<MapBin> Bins { get; set; } = new List<MapBin>();

        public string WareHouseDisplay => string.IsNullOrWhiteSpace(WareHouseCode)
            ? ""
            : string.IsNullOrWhiteSpace(WareHouseName)
                ? WareHouseCode.Trim()
                : $"{WareHouseCode.Trim()} - {WareHouseName.Trim()}";

        public string Title =>
            (string.IsNullOrWhiteSpace(WareHouseDisplay) ? "" : WareHouseDisplay + " / ") +
            (string.IsNullOrWhiteSpace(RackName) ? "(no rack)" : RackName.Trim());

        public int Occupied => Bins.Count(b => !b.IsEmpty);
        public int Total => Bins.Count;
        public int OccupancyPct => Total == 0 ? 0 : (int)Math.Round(Occupied * 100.0 / Total);
    }

    // ------------------------------------------------------------------
    // Item-wise Location tab: everywhere a given item is stocked, ordered
    // FIFO by the receiving invoice date (oldest stock first = release first).
    // ------------------------------------------------------------------
    public class ItemLocationRow
    {
        public int Rank { get; set; }                 // 1 = release first
        public string LocationRefNo { get; set; }
        public string LocationDisplay { get; set; }
        public string SequenceNumber { get; set; }     // R Number
        public string PONumber { get; set; }
        public string BatchNo { get; set; }
        public string ContainerNo { get; set; }
        public string UOM { get; set; }
        public decimal BalanceQty { get; set; }
        public DateTime ReceivedDate { get; set; }     // AccessoriesHeaders.InvoiceDate
    }

    public class WarehouseOption
    {
        public string WareHouseCode { get; set; }
        public string WareHouseName { get; set; }

        public string Display => string.IsNullOrWhiteSpace(WareHouseName)
            ? WareHouseCode
            : $"{WareHouseCode} - {WareHouseName}";
    }

    public class WarehouseMapViewModel
    {
        public string SelectedFactoryCode { get; set; }
        public string SelectedWarehouseCode { get; set; }
        public List<string> FactoryCodes { get; set; } = new List<string>();
        public List<WarehouseOption> Warehouses { get; set; } = new List<WarehouseOption>();
        public List<MapRack> Racks { get; set; } = new List<MapRack>();

        public bool HasSelection => !string.IsNullOrWhiteSpace(SelectedFactoryCode);

        public int TotalBins => Racks.Sum(r => r.Total);
        public int OccupiedBins => Racks.Sum(r => r.Occupied);
        public int EmptyBins => TotalBins - OccupiedBins;

        public int DistinctItems =>
            Racks.SelectMany(r => r.Bins)
                 .SelectMany(b => b.LiveItems)
                 .Where(i => !string.IsNullOrWhiteSpace(i.ItemCode))
                 .Select(i => i.ItemCode)
                 .Distinct()
                 .Count();

        public List<UomTotal> GrandUomTotals =>
            Racks.SelectMany(r => r.Bins)
                 .SelectMany(b => b.LiveItems)
                 .GroupBy(i => string.IsNullOrWhiteSpace(i.UOM) ? "-" : i.UOM.Trim())
                 .Select(g => new UomTotal { Uom = g.Key, Qty = g.Sum(x => x.BalanceQty) })
                 .OrderBy(x => x.Uom)
                 .ToList();
    }
}