using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace StoresManagementSystem.Models.AccessoriesUnloading
{
    // Total returned qty (Module Management > Return > Accessories) per
    // Factory + Item Code + UOM. Returns have no barcode, so they're added to
    // the item-level summaries only, never to a barcode row.
    public class AccessoriesReturnTotal
    {
        public string FactoryCode { get; set; }
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public string UOM { get; set; }
        public decimal Qty { get; set; }
    }

    // One row of the Accessories Inventory Status screen.
    // Built from AccessoriesDetails + AccessoriesHeaders + Location.
    public class AccessoriesInventory
    {
        public string SequenceNumber { get; set; }   
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public string PONumber { get; set; }
        public string BatchNo { get; set; }
        public string ContainerNo { get; set; }
        public decimal Qty { get; set; }            
        public string UOM { get; set; }
        public string LocationRefNo { get; set; }    // Location SequenceNumber

        // Stored as nvarchar(50) in AccessoriesDetails
        public string UpdateQtyRaw { get; set; }
        public string IssuQtyRaw { get; set; }

        public string InvoiceNumber { get; set; }
        public DateTime? InvoiceDate { get; set; }
        public string SupplierCode { get; set; }
        public string FactoryCode { get; set; }

        // From the Location table (via LocationRefNo = Location.SequenceNumber)
        public string WareHouseCode { get; set; }
        public string RackName { get; set; }
        public string ShellName { get; set; }
        public string BinName { get; set; }
        public string LocationFactoryCode { get; set; }   // Location.FactoryCode - the factory the item is PHYSICALLY stored at

        // Factory-wise inventory is driven by where the item actually sits
        // (Location.FactoryCode), not which factory's invoice it arrived on
        // (AccessoriesHeaders.FactoryCode) - the same item code can be received
        // under one factory and stored/split across another. Falls back to the
        // header's FactoryCode only when the item has no location yet.
        public string EffectiveFactoryCode =>
            string.IsNullOrWhiteSpace(LocationFactoryCode) ? FactoryCode : LocationFactoryCode;

        // ---- Quantity logic -------------------------------------------------

        private static decimal ParseQty(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return 0m;
            var t = s.Trim().Replace(",", "");
            return decimal.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0m;
        }

        public decimal UpdateQty => ParseQty(UpdateQtyRaw);
        public decimal IssuQty => ParseQty(IssuQtyRaw);

        // AccessoriesDetails.NoCount - how many child barcodes were split off
        // this row. > 0 means this is a split PARENT.
        public int NoCount { get; set; }

        // Per-roll/per-barcode rule: if THIS row's Update Qty is a real (non-zero)
        // value, use it; if it's 0, fall back to this row's own originally
        // received Qty instead (the Issue screen writes 0 when nobody entered
        // an Update Qty, so on a normal row 0 means "not entered").
        // EXCEPTION - split parents: Split writes the parent's remaining qty
        // into Update Qty, so a parent whose whole qty was split off really
        // holds 0. Falling back to Qty there brought the full received qty back
        // as stock on top of the children (double-counted). Same rule as
        // GetAccessoryAvailableQty in IssuingController.
        public decimal BaseQty => UpdateQty > 0 || NoCount > 0 ? UpdateQty : Qty;

        // Balance = UpdateQty - IssuQty
        public decimal BalanceQty => BaseQty - IssuQty;

        public bool IsFullyIssued => BalanceQty <= 0m;

        // ---- Location -------------------------------------------------------

        public bool IsStored => !string.IsNullOrWhiteSpace(LocationRefNo);

        // Hold/Reject are NOT a separate status column - they're just a normal
        // Location whose Rack is literally named "Hold" / "Reject" (created via
        // Location Management like any other rack). An item is "on hold" purely
        // because its LocationRefNo happens to point there. No schema change
        // needed, and it works the same way for Fabric's InvoiceItemDetails.
        public bool IsOnHold => string.Equals((RackName ?? "").Trim(), "Hold", StringComparison.OrdinalIgnoreCase);
        public bool IsRejected => string.Equals((RackName ?? "").Trim(), "Reject", StringComparison.OrdinalIgnoreCase);

        // Human-readable location, e.g. "CML-WH001 / A / A41"
        public string LocationDisplay
        {
            get
            {
                if (string.IsNullOrWhiteSpace(LocationRefNo)) return "";
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(WareHouseCode)) parts.Add(WareHouseCode);
                if (!string.IsNullOrWhiteSpace(RackName)) parts.Add(RackName);
                if (!string.IsNullOrWhiteSpace(ShellName)) parts.Add(ShellName);
                if (!string.IsNullOrWhiteSpace(BinName)) parts.Add(BinName);
                return parts.Count > 0 ? string.Join(" / ", parts) : LocationRefNo;
            }
        }
    }

    // One row of the "All Inventory" (Factory = null) or "Factory-wise Summary"
    // tab of Accessories Inventory Status, and of their Excel exports.
    public class AccessoriesSummaryRow
    {
        public string Factory { get; set; }
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public string Uom { get; set; }
        public int Records { get; set; }
        public decimal ReceivedQty { get; set; }
        public decimal UpdateQty { get; set; }
        public decimal Issued { get; set; }
        public decimal Hold { get; set; }
        public decimal Reject { get; set; }
        public decimal ReturnQty { get; set; }

        // Balance Qty = Update Qty - (Hold Qty + Reject Qty + (Issued Qty - Return Qty))
        // - returned qty comes back off what was issued.
        public decimal Balance => UpdateQty - (Hold + Reject + (Issued - ReturnQty));
    }

    // Shared by the Inventory Status view and its Excel exports so they never drift apart.
    public static class AccessoriesInventorySummary
    {
        // Trimmed + case-insensitive: stray whitespace/case differences in
        // ItemCode/UOM/Factory between receiving records must not split one item
        // into two rows.
        private static string Norm(string v) => string.IsNullOrWhiteSpace(v) ? "" : v.Trim().ToUpperInvariant();

        private static bool IsSplitChild(AccessoriesInventory v) =>
            !string.IsNullOrEmpty(v.SequenceNumber) && v.SequenceNumber.Contains('-');

        private static string First(IEnumerable<string> values) =>
            values.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))?.Trim();

        // byFactory = false: one row per Item Code + UOM ("All Inventory").
        // byFactory = true:  one row per Factory + Item Code + UOM, where Factory is
        // EffectiveFactoryCode (physical Location.FactoryCode, falling back to the
        // receiving invoice's) - the same Item Code stored in two factories is two rows.
        //
        // Every row counts (parent + split children, Hold/Reject too); split children
        // are only left out of Records. Received Qty sums each row's own Qty, Update
        // Qty sums each row's BaseQty, and Hold/Reject are BaseQty of rows whose
        // Location Rack is "Hold"/"Reject". Return Qty comes from AccessoriesReturns
        // (no barcode) and is added to Balance; an item that was only ever returned
        // still gets a row.
        public static List<AccessoriesSummaryRow> Build(
            IEnumerable<AccessoriesInventory> inventory,
            IEnumerable<AccessoriesReturnTotal> returns,
            bool byFactory)
        {
            string Key(string factory, string itemCode, string uom) =>
                (byFactory ? Norm(factory) : "") + "|" + Norm(itemCode) + "|" + Norm(uom);

            var rows = inventory
                .Where(x => !string.IsNullOrWhiteSpace(x.ItemCode))
                .GroupBy(x => Key(x.EffectiveFactoryCode, x.ItemCode, x.UOM))
                .ToDictionary(g => g.Key, g => new AccessoriesSummaryRow
                {
                    Factory = byFactory ? (First(g.Select(v => v.EffectiveFactoryCode)) ?? "(no factory)") : null,
                    ItemCode = First(g.Select(v => v.ItemCode)) ?? "",
                    ItemName = g.Select(v => v.ItemName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "-",
                    Uom = First(g.Select(v => v.UOM)) ?? "(no UOM)",
                    Records = g.Count(v => !IsSplitChild(v)),
                    ReceivedQty = g.Sum(v => v.Qty),
                    UpdateQty = g.Sum(v => v.BaseQty),
                    Issued = g.Sum(v => v.IssuQty),
                    Hold = g.Where(v => v.IsOnHold).Sum(v => v.BaseQty),
                    Reject = g.Where(v => v.IsRejected).Sum(v => v.BaseQty)
                });

            foreach (var r in (returns ?? Enumerable.Empty<AccessoriesReturnTotal>()).Where(r => !string.IsNullOrWhiteSpace(r.ItemCode)))
            {
                var key = Key(r.FactoryCode, r.ItemCode, r.UOM);
                if (!rows.TryGetValue(key, out var row))
                {
                    row = new AccessoriesSummaryRow
                    {
                        Factory = byFactory ? (string.IsNullOrWhiteSpace(r.FactoryCode) ? "(no factory)" : r.FactoryCode.Trim()) : null,
                        ItemCode = r.ItemCode.Trim(),
                        ItemName = string.IsNullOrWhiteSpace(r.ItemName) ? "-" : r.ItemName,
                        Uom = string.IsNullOrWhiteSpace(r.UOM) ? "(no UOM)" : r.UOM.Trim()
                    };
                    rows[key] = row;
                }
                row.ReturnQty += r.Qty;
            }

            return rows.Values
                .OrderBy(x => x.Factory).ThenBy(x => x.ItemCode).ThenBy(x => x.Uom)
                .ToList();
        }
    }
}