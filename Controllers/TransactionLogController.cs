using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace StoresManagementSystem.Controllers
{
    // Item Code History - pick an item code and see every roll (Fabric) or
    // barcode (Accessories) ever received under it, each with its own
    // Received / Split / Issued / current-location timeline.
    public class TransactionLogController : Controller
    {
        private readonly StoresDbContext _context;
        private readonly string _cs;

        public TransactionLogController(StoresDbContext context, IConfiguration config)
        {
            _context = context;
            _cs = config.GetConnectionString("DefaultConnection");
        }

        public async Task<IActionResult> Index()
        {
            // Item code options for the two <datalist> pickers - same pattern
            // used by Accessories Inventory Status's Item-wise Search box.
            ViewBag.FabricItems = await _context.ItemMaster
                .Where(i => !i.IsDeleted && i.ItemType == "Fabric")
                .OrderBy(i => i.ItemCode)
                .Select(i => new { i.ItemCode, i.ItemName })
                .Distinct()
                .ToListAsync();

            ViewBag.AccessoriesItems = await _context.ItemMaster
                .Where(i => !i.IsDeleted && i.ItemType == "Accessories")
                .OrderBy(i => i.ItemCode)
                .Select(i => new { i.ItemCode, i.ItemName })
                .Distinct()
                .ToListAsync();

            return View();
        }

        private static decimal ParseQty(string s) =>
            !string.IsNullOrWhiteSpace(s) && decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0m;

        // =================================================================
        // GET: item codes for the dropdown, filtered by Fabric/Accessories
        // =================================================================
        [HttpGet]
        public async Task<IActionResult> GetItemCodes(string type, string search)
        {
            var q = _context.ItemMaster.Where(i => !i.IsDeleted && i.ItemType == type);
            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                q = q.Where(i => i.ItemCode.Contains(search) || i.ItemName.Contains(search));
            }
            var items = await q.OrderBy(i => i.ItemCode)
                .Select(i => new { itemCode = i.ItemCode, itemName = i.ItemName })
                .Distinct()
                .Take(50)
                .ToListAsync();
            return Ok(items);
        }

        // =================================================================
        // GET: every Fabric roll under an item code, each with its own
        // Received / Split / Issued / current-location timeline.
        // =================================================================
        [HttpGet]
        public async Task<IActionResult> GetFabricHistory(string itemCode)
        {
            if (string.IsNullOrWhiteSpace(itemCode))
                return Ok(new { success = false, message = "Please select an item code" });

            // InvoiceItem.ItemCode is [NotMapped] (no such column in the real
            // table - only ItemID is) - resolve the ItemMaster row(s) for this
            // item code first, same pattern as ItemMasterController.GetItems.
            var itemIds = await _context.ItemMaster
                .Where(i => i.ItemCode == itemCode)
                .Select(i => i.ItemID)
                .ToListAsync();

            var rolls = itemIds.Count > 0
                ? await _context.InvoiceItemDetails
                    .Include(ii => ii.Invoice)
                    .Where(ii => itemIds.Contains(ii.ItemID))
                    .OrderByDescending(ii => ii.CreatedAt)
                    .ToListAsync()
                : new List<InvoiceItem>();

            var rollNumbers = rolls.Where(r => !string.IsNullOrWhiteSpace(r.SequenceNumber))
                .Select(r => r.SequenceNumber).Distinct().ToList();

            // Issue events - a real per-transaction log (unlike Accessories,
            // which only keeps a running IssuQty total).
            var issueEvents = rollNumbers.Count > 0
                ? await _context.IssuingDetails.Include(d => d.Issuing)
                    .Where(d => rollNumbers.Contains(d.RollBarcode))
                    .ToListAsync()
                : new List<IssuingDetail>();

            // Current storage location.
            var refNos = rolls.Where(r => !string.IsNullOrWhiteSpace(r.LocationRefNo))
                .Select(r => r.LocationRefNo.Trim()).Distinct().ToList();
            var locations = refNos.Count > 0
                ? await _context.Location.Where(l => refNos.Contains(l.SequenceNumber)).ToListAsync()
                : new List<Location>();
            var locByRef = locations.Where(l => !string.IsNullOrWhiteSpace(l.SequenceNumber))
                .GroupBy(l => l.SequenceNumber.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Split roll ("<parent>-1", ...) records "Split from parent roll
            // <parent>" in its own Comment (see IssuingController.ProcessSplitFabric)
            // - there's no dedicated split-history table for Fabric like
            // Accessories has, so this Comment convention is the only record.
            const string splitPrefix = "Split from parent roll ";
            string ParentOf(InvoiceItem r) =>
                (r.Comment ?? "").StartsWith(splitPrefix) ? r.Comment.Substring(splitPrefix.Length).Trim() : null;

            var result = rolls.Select(r =>
            {
                Location loc = null;
                if (!string.IsNullOrWhiteSpace(r.LocationRefNo))
                    locByRef.TryGetValue(r.LocationRefNo.Trim(), out loc);

                var parentRoll = ParentOf(r);
                var childRolls = rolls.Where(x => ParentOf(x) == r.SequenceNumber)
                    .Select(x => x.SequenceNumber).ToList();

                var events = new List<object>
                {
                    new
                    {
                        type = "Received",
                        date = (DateTime?)r.Invoice?.InvoiceDate,
                        detail = $"Invoice {r.Invoice?.InvoiceNumber ?? "-"}",
                        qty = r.QtyMTS,
                        by = r.CreatedBy
                    }
                };

                if (parentRoll != null)
                    events.Add(new { type = "Split", date = (DateTime?)r.CreatedAt, detail = $"Split off from parent roll {parentRoll}", qty = r.QtyMTS, by = r.ModifiedBy ?? r.CreatedBy });

                foreach (var c in childRolls)
                    events.Add(new { type = "Split", date = (DateTime?)(r.UpdatedAt ?? r.CreatedAt), detail = $"Split off child roll {c}", qty = (decimal?)null, by = r.ModifiedBy });

                foreach (var ie in issueEvents.Where(x => x.RollBarcode == r.SequenceNumber).OrderBy(x => x.CreatedDate))
                {
                    var to = ie.Issuing?.ToFactoryCode;
                    var toText = !string.IsNullOrWhiteSpace(to) ? to : ie.Issuing?.ToWarehouseCode;
                    events.Add(new
                    {
                        type = "Issued",
                        date = (DateTime?)ie.CreatedDate,
                        detail = $"{ie.Issuing?.FromFactoryCode ?? "-"} -> {toText ?? "-"} (Txn {ie.Issuing?.TransactionOrderId ?? "-"})",
                        qty = (decimal?)ie.Quantity,
                        by = ie.CreatedBy
                    });
                }

                var orderedEvents = events.OrderBy(e => ((dynamic)e).date ?? DateTime.MinValue).ToList();

                return new
                {
                    rollNumber = r.SequenceNumber,
                    po = r.PONumber,
                    lotNo = r.LotNo,
                    quality = r.Quality,
                    colour = r.Colour,
                    qtyMTS = r.QtyMTS,
                    netWeightKG = r.NetWeightKG,
                    status = r.Status,
                    invoiceNumber = r.Invoice?.InvoiceNumber,
                    invoiceDate = r.Invoice?.InvoiceDate,
                    locationRefNo = r.LocationRefNo,
                    wareHouseCode = loc?.WareHouseCode,
                    rackName = loc?.RackName,
                    shellName = loc?.ShellName,
                    binName = loc?.BinName,
                    stored = loc != null,
                    events = orderedEvents
                };
            }).ToList();

            return Ok(new { success = true, items = result });
        }

        // =================================================================
        // GET: every Accessories barcode under an item code, each with its
        // own Received / Split / Excess / Issued(snapshot) / current-location
        // timeline. Accessories has no per-transaction issue log like Fabric
        // does (IssuingDetail) - only a running IssuQty total on the row
        // itself - so "Issued" here is the current total, not a full log.
        // =================================================================
        [HttpGet]
        public async Task<IActionResult> GetAccessoriesHistory(string itemCode)
        {
            if (string.IsNullOrWhiteSpace(itemCode))
                return Ok(new { success = false, message = "Please select an item code" });

            var details = await _context.AccessoriesDetails
                .Include(d => d.Header)
                .Include(d => d.Color)
                .Include(d => d.Size)
                .Where(d => d.ItemCode == itemCode)
                .OrderByDescending(d => d.Id)
                .ToListAsync();

            var refNos = details.Where(d => !string.IsNullOrWhiteSpace(d.LocationRefNo))
                .Select(d => d.LocationRefNo.Trim()).Distinct().ToList();
            var locations = refNos.Count > 0
                ? await _context.Location.Where(l => refNos.Contains(l.SequenceNumber)).ToListAsync()
                : new List<Location>();
            var locByRef = locations.Where(l => !string.IsNullOrWhiteSpace(l.SequenceNumber))
                .GroupBy(l => l.SequenceNumber.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var seqNumbers = details.Select(d => d.SequenceNumber).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();

            var splitHistory = seqNumbers.Count > 0
                ? await _context.AccessoriesSplitHistory
                    .Where(h => seqNumbers.Contains(h.ParentRNumber) || seqNumbers.Contains(h.ChildRNumber))
                    .ToListAsync()
                : new List<AccessoriesSplitHistory>();

            // AccessoriesExcessHistory isn't an EF entity (created via raw SQL
            // in AccessoriesIssuingRepository) - read it the same way.
            var excessHistory = new List<(string ParentRNumber, string ChildRNumber, decimal ExcessQty, DateTime CreatedDate, string CreatedBy)>();
            if (seqNumbers.Count > 0)
            {
                using var con = new SqlConnection(_cs);
                await con.OpenAsync();
                using var checkCmd = new SqlCommand("SELECT OBJECT_ID('dbo.AccessoriesExcessHistory', 'U')", con);
                var checkResult = await checkCmd.ExecuteScalarAsync();
                var tableExists = checkResult != null && checkResult != DBNull.Value;
                if (tableExists)
                {
                    var paramNames = seqNumbers.Select((_, i) => "@p" + i).ToList();
                    var sql = $@"SELECT ParentRNumber, ChildRNumber, ExcessQty, CreatedDate, CreatedBy
                                 FROM AccessoriesExcessHistory
                                 WHERE ParentRNumber IN ({string.Join(",", paramNames)}) OR ChildRNumber IN ({string.Join(",", paramNames)})";
                    using var cmd = new SqlCommand(sql, con);
                    for (int i = 0; i < seqNumbers.Count; i++)
                        cmd.Parameters.AddWithValue(paramNames[i], seqNumbers[i]);
                    using var rd = await cmd.ExecuteReaderAsync();
                    while (await rd.ReadAsync())
                    {
                        excessHistory.Add((
                            rd["ParentRNumber"] as string,
                            rd["ChildRNumber"] as string,
                            rd["ExcessQty"] == DBNull.Value ? 0m : Convert.ToDecimal(rd["ExcessQty"]),
                            rd["CreatedDate"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(rd["CreatedDate"]),
                            rd["CreatedBy"] as string
                        ));
                    }
                }
            }

            var result = details.Select(d =>
            {
                Location loc = null;
                if (!string.IsNullOrWhiteSpace(d.LocationRefNo))
                    locByRef.TryGetValue(d.LocationRefNo.Trim(), out loc);

                var events = new List<object>
                {
                    new
                    {
                        type = "Received",
                        date = (DateTime?)(d.Header?.InvoiceDate),
                        detail = $"Invoice {d.Header?.InvoiceNumber ?? "-"}",
                        qty = (decimal?)d.Qty,
                        by = d.Header?.CreatedBy
                    }
                };

                foreach (var sh in splitHistory.Where(h => h.ChildRNumber == d.SequenceNumber))
                    events.Add(new { type = "Split", date = (DateTime?)sh.SplitDate, detail = $"Split off from parent {sh.ParentRNumber}", qty = (decimal?)sh.SplitQty, by = sh.SplitBy });

                foreach (var sh in splitHistory.Where(h => h.ParentRNumber == d.SequenceNumber))
                    events.Add(new { type = "Split", date = (DateTime?)sh.SplitDate, detail = $"Split off child barcode {sh.ChildRNumber}", qty = (decimal?)sh.SplitQty, by = sh.SplitBy });

                foreach (var eh in excessHistory.Where(h => h.ChildRNumber == d.SequenceNumber))
                    events.Add(new { type = "Excess", date = (DateTime?)eh.CreatedDate, detail = $"Excess barcode created against parent {eh.ParentRNumber}", qty = (decimal?)eh.ExcessQty, by = eh.CreatedBy });

                foreach (var eh in excessHistory.Where(h => h.ParentRNumber == d.SequenceNumber))
                    events.Add(new { type = "Excess", date = (DateTime?)eh.CreatedDate, detail = $"Excess barcode {eh.ChildRNumber} created against this barcode", qty = (decimal?)eh.ExcessQty, by = eh.CreatedBy });

                var issuQty = ParseQty(d.IssuQty);
                if (issuQty > 0)
                    events.Add(new { type = "Issued", date = d.LastUpdated, detail = "Current issued total (no per-transaction log kept for Accessories)", qty = (decimal?)issuQty, by = d.ModifiedBy });

                var orderedEvents = events.OrderBy(e => ((dynamic)e).date ?? DateTime.MinValue).ToList();

                return new
                {
                    sequenceNumber = d.SequenceNumber,
                    poNumber = d.PONumber,
                    batchNo = d.BatchNo,
                    containerNo = d.ContainerNo,
                    colorName = d.Color?.ColorName,
                    sizeName = d.Size?.SizeCode,
                    uom = d.UOM,
                    qty = d.Qty,
                    updateQty = d.UpdateQty,
                    issuQty = d.IssuQty,
                    invoiceNumber = d.Header?.InvoiceNumber,
                    invoiceDate = d.Header?.InvoiceDate,
                    locationRefNo = d.LocationRefNo,
                    wareHouseCode = loc?.WareHouseCode,
                    rackName = loc?.RackName,
                    shellName = loc?.ShellName,
                    binName = loc?.BinName,
                    stored = loc != null,
                    events = orderedEvents
                };
            }).ToList();

            return Ok(new { success = true, items = result });
        }
    }
}
