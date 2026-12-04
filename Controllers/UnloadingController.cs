using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using System.Linq;
using System.Threading.Tasks;
using System;
using System.Collections.Generic;

namespace StoresManagementSystem.Controllers
{
    public class UnloadingController : Controller
    {
        private readonly StoresDbContext _context;

        public UnloadingController(StoresDbContext context)
        {
            _context = context;
        }

        // GET: Unloading
        public async Task<IActionResult> Index()
        {
            return View(await _context.Unloading.OrderByDescending(u => u.CreatedAt).ToListAsync());
        }

        // POST: Unloading/AddInspection
        [HttpPost]
        public async Task<IActionResult> AddInspection([FromBody] InspectionData model)
        {
            if (model == null) return Json(new { success = false, message = "Invalid data." });
            try
            {
                int processedCount = 0; List<string> notFound = new(), skipped = new();
                foreach (var pair in model.LocationRefNoPairs)
                {
                    _context.Add(new Unloading { Location = pair.Location, ReferenceNumber = pair.ReferenceNumber, RollStatus = "Inspection", ScannedAt = DateTime.Now, CreatedAt = DateTime.Now, CreatedBy = User.Identity?.Name });
                    var item = await _context.InvoiceItemDetails.FirstOrDefaultAsync(i => i.SequenceNumber == pair.ReferenceNumber);
                    if (item != null)
                    {
                        if (!string.IsNullOrEmpty(item.Status) && item.Status.Trim().ToLower() != "pending") { skipped.Add(pair.ReferenceNumber); }
                        else { item.Status = "Inspection"; item.LocationRefNo = pair.Location; item.UpdatedAt = DateTime.Now; item.ModifiedBy = User.Identity?.Name ?? "System"; processedCount++; }
                    }
                    else { notFound.Add(pair.ReferenceNumber); }
                }
                await _context.SaveChangesAsync();
                string msg = $"Processed {processedCount} items.";
                if (skipped.Any()) msg += $" Skipped: {string.Join(", ", skipped)}.";
                if (notFound.Any()) msg += $" Not found: {string.Join(", ", notFound)}";
                return Json(new { success = true, message = msg });
            }
            catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
        }

        // POST: Unloading/BulkUpdateStoring
        [HttpPost]
        public async Task<IActionResult> BulkUpdateStoring([FromBody] InspectionData model)
        {
            if (model?.LocationRefNoPairs == null) return Json(new { success = false, message = "Invalid data." });
            try
            {
                int processedCount = 0; List<string> notFound = new(), skipped = new();
                foreach (var pair in model.LocationRefNoPairs)
                {
                    if (string.IsNullOrEmpty(pair.Location) || string.IsNullOrEmpty(pair.ReferenceNumber)) { notFound.Add("Empty"); continue; }
                    var item = await _context.InvoiceItemDetails.FirstOrDefaultAsync(i => i.SequenceNumber == pair.ReferenceNumber);
                    if (item != null)
                    {
                        if (item.Status?.Trim().ToLower() == "stored") { skipped.Add(pair.ReferenceNumber); }
                        else { item.Status = "Stored"; item.LocationRefNo = pair.Location; item.UpdatedAt = DateTime.Now; item.ModifiedBy = User.Identity?.Name ?? "System"; processedCount++; }
                    }
                    else { notFound.Add(pair.ReferenceNumber); continue; }

                    var currentUser = User.Identity?.Name ?? "System";
                    var existingId = await _context.Unloading.Where(u => u.ReferenceNumber == pair.ReferenceNumber).Select(u => u.Id).FirstOrDefaultAsync();
                    if (existingId > 0) await _context.Database.ExecuteSqlRawAsync("UPDATE Unloading SET Location={0}, IsStored=1, RollStatus={1}, ScannedAt={2}, ModifiedBy={4} WHERE Id={3}", pair.Location, "Stored", DateTime.Now, existingId, currentUser);
                    else _context.Add(new Unloading { Location = pair.Location, ReferenceNumber = pair.ReferenceNumber, IsStored = true, RollStatus = "Stored", ScannedAt = DateTime.Now, CreatedAt = DateTime.Now, CreatedBy = currentUser });
                }
                await _context.SaveChangesAsync();
                string msg = $"Stored {processedCount} items.";
                if (skipped.Any()) msg += $" Already stored: {string.Join(", ", skipped)}.";
                if (notFound.Any()) msg += $" Not found: {string.Join(", ", notFound)}";
                return Json(new { success = true, message = msg });
            }
            catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
        }

        // POST: Unloading/BulkUpdateMismatch
        [HttpPost]
        public async Task<IActionResult> BulkUpdateMismatch([FromBody] BulkMismatchData model)
        {
            if (model == null) return Json(new { success = false, message = "Invalid data." });
            try
            {
                int processedCount = 0; List<string> notFound = new(), skipped = new();
                foreach (var pair in model.LocationRefNoCommentPairs)
                {
                    _context.Add(new Unloading { Location = pair.Location, ReferenceNumber = pair.ReferenceNumber, Comment = pair.Comment, RollStatus = "Mismatch", ScannedAt = DateTime.Now, CreatedAt = DateTime.Now, CreatedBy = User.Identity?.Name ?? "System" });
                    var item = await _context.InvoiceItemDetails.FirstOrDefaultAsync(i => i.SequenceNumber == pair.ReferenceNumber);
                    if (item != null)
                    {
                        var st = string.IsNullOrEmpty(item.Status) ? null : item.Status.Trim().ToLower();
                        if (!string.IsNullOrEmpty(st) && st != "pending" && st != "inspection") { skipped.Add(pair.ReferenceNumber); }
                        else { item.Status = "Mismatch"; item.LocationRefNo = pair.Location; item.Comment = pair.Comment; item.UpdatedAt = DateTime.Now; item.ModifiedBy = User.Identity?.Name ?? "System"; processedCount++; }
                    }
                    else { notFound.Add(pair.ReferenceNumber); }
                }
                await _context.SaveChangesAsync();
                string msg = $"Processed {processedCount} items.";
                if (skipped.Any()) msg += $" Skipped: {string.Join(", ", skipped)}.";
                if (notFound.Any()) msg += $" Not found: {string.Join(", ", notFound)}";
                return Json(new { success = true, message = msg });
            }
            catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
        }

        // GET: CheckItemStatus
        [HttpGet]
        public async Task<IActionResult> CheckItemStatus(string sequenceNumber)
        {
            var item = await _context.InvoiceItemDetails.Include(i => i.Invoice).ThenInclude(inv => inv.Supplier).Include(i => i.Item).Where(i => i.SequenceNumber == sequenceNumber).Select(i => new { i.SequenceNumber, i.RollNumber, i.Status, ItemCode = i.Item.ItemCode, SupplierName = i.Invoice.Supplier.SName }).FirstOrDefaultAsync();
            if (item == null) return Json(new { success = false, message = "Not found", canProcess = false });
            bool canProcess = string.IsNullOrEmpty(item.Status) || item.Status.ToLower() == "pending" || item.Status.ToLower() == "inspection";
            return Json(new { success = true, data = item, canProcess, message = canProcess ? "Ready" : $"Already: {item.Status}" });
        }

        // GET: GetStatusCounts
        [HttpGet]
        public async Task<IActionResult> GetStatusCounts() => Json(new { success = true, inspectionCount = await _context.InvoiceItemDetails.CountAsync(i => i.Status == "Inspection"), storedCount = await _context.InvoiceItemDetails.CountAsync(i => i.Status == "Stored"), mismatchCount = await _context.InvoiceItemDetails.CountAsync(i => i.Status == "Mismatch") });

        // GET: GetStatusReport
        [HttpGet]
        public async Task<IActionResult> GetStatusReport()
        {
            var report = new List<object>();
            foreach (var s in new[] { "Inspection", "Stored", "Mismatch" })
            {
                var items = await _context.InvoiceItemDetails.Include(i => i.Invoice).ThenInclude(inv => inv.Supplier).Include(i => i.Item).Where(i => i.Status == s).OrderByDescending(x => x.UpdatedAt).Take(10).Select(i => new { i.SequenceNumber, i.RollNumber, ItemCode = i.Item.ItemCode, InvoiceNumber = i.Invoice.InvoiceNumber, SupplierName = i.Invoice.Supplier.SName, LocationRefNo = i.LocationRefNo, UpdatedAt = i.UpdatedAt }).ToListAsync();
                report.Add(new { Status = s, Count = items.Count, Items = items });
            }
            return Json(new { success = true, data = report });
        }

        #region Location Dropdown APIs
        [HttpGet] public async Task<IActionResult> GetFactories() => Json(new { success = true, data = await _context.Factory.OrderBy(f => f.FactoryName).Select(f => new { f.FactoryCode, f.FactoryName }).ToListAsync() });
        [HttpGet] public async Task<IActionResult> GetWarehousesForDropdown(string factoryCode) => Json(new { success = true, data = await _context.WareHouse.Where(w => w.FactoryCode == factoryCode).OrderBy(w => w.WareHouseName).Select(w => new { w.WareHouseCode, w.WareHouseName }).ToListAsync() });
        [HttpGet] public async Task<IActionResult> GetRacksByWarehouse(string factoryCode, string warehouseCode) => Json(new { success = true, data = await _context.Location.Where(l => l.FactoryCode == factoryCode && l.WareHouseCode == warehouseCode && !string.IsNullOrEmpty(l.RackName) && l.ActiveStatus == true).Select(l => l.RackName).Distinct().OrderBy(r => r).ToListAsync() });
        [HttpGet] public async Task<IActionResult> GetShellsByRack(string factoryCode, string warehouseCode, string rackName) => Json(new { success = true, data = await _context.Location.Where(l => l.FactoryCode == factoryCode && l.WareHouseCode == warehouseCode && l.RackName == rackName && !string.IsNullOrEmpty(l.ShellName) && l.ActiveStatus == true).Select(l => l.ShellName).Distinct().OrderBy(s => s).ToListAsync() });
        [HttpGet] public async Task<IActionResult> GetBinsByShell(string factoryCode, string warehouseCode, string rackName, string shellName) => Json(new { success = true, data = await _context.Location.Where(l => l.FactoryCode == factoryCode && l.WareHouseCode == warehouseCode && l.RackName == rackName && l.ShellName == shellName && !string.IsNullOrEmpty(l.BinName) && l.ActiveStatus == true).Select(l => l.BinName).Distinct().OrderBy(b => b).ToListAsync() });

        // NEW: Get Location Sequence Number based on dropdown selections
        [HttpGet]
        public async Task<IActionResult> GetLocationSequence(string factoryCode, string warehouseCode, string rackName, string shellName, string binName)
        {
            try
            {
                var query = _context.Location.AsQueryable()
                    .Where(l => l.FactoryCode == factoryCode && l.WareHouseCode == warehouseCode && l.ActiveStatus == true);

                if (!string.IsNullOrEmpty(rackName))
                    query = query.Where(l => l.RackName == rackName);
                else
                    query = query.Where(l => string.IsNullOrEmpty(l.RackName));

                if (!string.IsNullOrEmpty(shellName))
                    query = query.Where(l => l.ShellName == shellName);
                else if (!string.IsNullOrEmpty(rackName)) // Only check shell null if rack was provided
                    query = query.Where(l => string.IsNullOrEmpty(l.ShellName));

                if (!string.IsNullOrEmpty(binName))
                    query = query.Where(l => l.BinName == binName);
                else if (!string.IsNullOrEmpty(shellName)) // Only check bin null if shell was provided
                    query = query.Where(l => string.IsNullOrEmpty(l.BinName));

                var sequenceNumber = await query.Select(l => l.SequenceNumber).FirstOrDefaultAsync();

                if (!string.IsNullOrEmpty(sequenceNumber))
                    return Json(new { success = true, sequenceNumber = sequenceNumber });

                return Json(new { success = false, message = "No matching location sequence found." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }
        #endregion
    }

    public class InspectionData { public int RollCount { get; set; } public List<LocationRefNoPair> LocationRefNoPairs { get; set; } = new(); }
    public class LocationRefNoPair { public string Location { get; set; } public string ReferenceNumber { get; set; } }
    public class BulkMismatchData { public int RollCount { get; set; } public List<LocationRefNoCommentPair> LocationRefNoCommentPairs { get; set; } = new(); }
    public class LocationRefNoCommentPair { public string Location { get; set; } public string ReferenceNumber { get; set; } public string Comment { get; set; } }
}