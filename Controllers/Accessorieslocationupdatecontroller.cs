using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace StoresManagementSystem.Controllers
{
    public class AccessoriesLocationUpdateController : Controller
    {
        private readonly StoresDbContext _context;

        public AccessoriesLocationUpdateController(StoresDbContext context)
        {
            _context = context;
        }

        // GET: AccessoriesLocationUpdate
        public IActionResult Index()
        {
            return View();
        }

        // POST: AccessoriesLocationUpdate/BulkUpdateLocation
        // Moves accessories items to a new LocationRefNo and logs the move
        // into the existing Unloading table with RollStatus = "AccLocationUpdate".
        [HttpPost]
        public async Task<IActionResult> BulkUpdateLocation([FromBody] LocationUpdateRequest model)
        {
            if (model?.LocationRefNoPairs == null)
                return Json(new { success = false, message = "Invalid data." });

            try
            {
                int processedCount = 0;
                List<string> notFound = new();

                foreach (var pair in model.LocationRefNoPairs)
                {
                    if (string.IsNullOrEmpty(pair.Location) || string.IsNullOrEmpty(pair.ReferenceNumber))
                    {
                        notFound.Add("Empty");
                        continue;
                    }

                    var item = await _context.AccessoriesDetails
                        .FirstOrDefaultAsync(a => a.SequenceNumber == pair.ReferenceNumber);

                    if (item == null)
                    {
                        notFound.Add(pair.ReferenceNumber);
                        continue;
                    }

                    string oldLocation = item.LocationRefNo;

                    item.LocationRefNo = pair.Location;
                    // If LocationCode should follow the same value, uncomment:
                    // item.LocationCode = pair.Location;
                    item.ModifiedBy = User.Identity?.Name ?? "System";
                    item.LastUpdated = DateTime.Now;
                    processedCount++;

                    // Log the move into the SAME Unloading table used by the fabric flow,
                    // but tagged so accessories history can be filtered separately.
                    _context.Add(new Unloading
                    {
                        Location = pair.Location,
                        ReferenceNumber = pair.ReferenceNumber,
                        RollStatus = "AccLocationUpdate",
                        Comment = $"Accessories moved from {(string.IsNullOrEmpty(oldLocation) ? "N/A" : oldLocation)} " +
                                  $"(Item: {item.ItemCode ?? "N/A"}, PO: {item.PONumber ?? "N/A"})",
                        IsStored = true,
                        ScannedAt = DateTime.Now,
                        CreatedAt = DateTime.Now,
                        CreatedBy = User.Identity?.Name
                    });
                }

                await _context.SaveChangesAsync();

                string msg = $"Updated location for {processedCount} accessories item(s).";
                if (notFound.Any()) msg += $" Not found: {string.Join(", ", notFound)}";


                return Json(new { success = true, message = msg });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        // GET: CheckItemStatus - validates the scanned sequence number against AccessoriesDetails
        [HttpGet]
        public async Task<IActionResult> CheckItemStatus(string sequenceNumber)
        {
            var item = await _context.AccessoriesDetails
                .Where(a => a.SequenceNumber == sequenceNumber)
                .Select(a => new
                {
                    a.SequenceNumber,
                    a.ItemCode,
                    a.ItemName,
                    a.PONumber,
                    a.BatchNo,
                    a.ContainerNo,
                    a.Qty,
                    a.UOM,
                    a.LocationRefNo
                })
                .FirstOrDefaultAsync();

            if (item == null)
                return Json(new { success = false, message = "Not found", canProcess = false });

            bool canProcess = true;
            return Json(new
            {
                success = true,
                data = item,
                canProcess,
                message = $"Ready to move (current location: {(string.IsNullOrEmpty(item.LocationRefNo) ? "N/A" : item.LocationRefNo)})"
            });
        }

        // GET: GetLocationHistory - recent accessories location moves
        [HttpGet]
        public async Task<IActionResult> GetLocationHistory()
        {
            var history = await _context.Unloading
                .Where(u => u.RollStatus == "AccLocationUpdate")
                .OrderByDescending(u => u.CreatedAt)
                .Take(20)
                .Select(u => new
                {
                    u.ReferenceNumber,
                    NewLocation = u.Location,
                    u.Comment,
                    u.CreatedBy,
                    u.ScannedAt
                })
                .ToListAsync();

            return Json(new { success = true, data = history });
        }

        #region Location Dropdown APIs (same pattern as LocationUpdate)
        [HttpGet]
        public async Task<IActionResult> GetFactories() =>
            Json(new { success = true, data = await _context.Factory.OrderBy(f => f.FactoryName).Select(f => new { f.FactoryCode, f.FactoryName }).ToListAsync() });

        [HttpGet]
        public async Task<IActionResult> GetWarehousesForDropdown(string factoryCode) =>
            Json(new { success = true, data = await _context.WareHouse.Where(w => w.FactoryCode == factoryCode).OrderBy(w => w.WareHouseName).Select(w => new { w.WareHouseCode, w.WareHouseName }).ToListAsync() });

        [HttpGet]
        public async Task<IActionResult> GetRacksByWarehouse(string factoryCode, string warehouseCode) =>
            Json(new { success = true, data = await _context.Location.Where(l => l.FactoryCode == factoryCode && l.WareHouseCode == warehouseCode && !string.IsNullOrEmpty(l.RackName) && l.ActiveStatus == true).Select(l => l.RackName).Distinct().OrderBy(r => r).ToListAsync() });

        [HttpGet]
        public async Task<IActionResult> GetShellsByRack(string factoryCode, string warehouseCode, string rackName) =>
            Json(new { success = true, data = await _context.Location.Where(l => l.FactoryCode == factoryCode && l.WareHouseCode == warehouseCode && l.RackName == rackName && !string.IsNullOrEmpty(l.ShellName) && l.ActiveStatus == true).Select(l => l.ShellName).Distinct().OrderBy(s => s).ToListAsync() });

        [HttpGet]
        public async Task<IActionResult> GetBinsByShell(string factoryCode, string warehouseCode, string rackName, string shellName) =>
            Json(new { success = true, data = await _context.Location.Where(l => l.FactoryCode == factoryCode && l.WareHouseCode == warehouseCode && l.RackName == rackName && l.ShellName == shellName && !string.IsNullOrEmpty(l.BinName) && l.ActiveStatus == true).Select(l => l.BinName).Distinct().OrderBy(b => b).ToListAsync() });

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
                else if (!string.IsNullOrEmpty(rackName))
                    query = query.Where(l => string.IsNullOrEmpty(l.ShellName));

                if (!string.IsNullOrEmpty(binName))
                    query = query.Where(l => l.BinName == binName);
                else if (!string.IsNullOrEmpty(shellName))
                    query = query.Where(l => string.IsNullOrEmpty(l.BinName));

                var sequenceNumber = await query.Select(l => l.SequenceNumber).FirstOrDefaultAsync();

                if (!string.IsNullOrEmpty(sequenceNumber))
                    return Json(new { success = true, sequenceNumber });

                return Json(new { success = false, message = "No matching location sequence found." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }
        #endregion
    }
}