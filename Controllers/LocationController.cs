using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace StoresManagementSystem.Controllers
{
    [Authorize] // user must be logged in -> FactoryCode claim always available
    public class LocationController : Controller
    {
        private readonly StoresDbContext _context;

        public LocationController(StoresDbContext context)
        {
            _context = context;
        }

        // ==========================================================
        // Factory code of the CURRENTLY LOGGED IN user (from claims)
        // Set in LoginController: new Claim("FactoryCode", user.FactoryCode)
        // ==========================================================
        private string CurrentFactoryCode =>
            User.FindFirst("FactoryCode")?.Value;

        // =========================================================
        // Logged-in username used for every Save / Edit / Delete
        // =========================================================
        private string CurrentUser =>
            User?.Identity?.IsAuthenticated == true && !string.IsNullOrWhiteSpace(User.Identity.Name)
                ? User.Identity.Name
                : "SYSTEM";

        // ==============================
        // GET: Location (READ ONLY)
        // Shows ONLY the login user's factory records
        // ==============================
        public async Task<IActionResult> Index()
        {
            var factoryCode = CurrentFactoryCode;

            if (string.IsNullOrEmpty(factoryCode))
                return RedirectToAction("Index", "Login");

            var locations = await _context.Location
                .Include(l => l.Factory)
                .Include(l => l.WareHouse)
                .Where(l => l.FactoryCode == factoryCode && !l.IsDeleted)   // <-- FILTER
                .OrderBy(l => l.SequenceNumber)
                .ToListAsync();

            // Only the logged-in factory goes to the dropdown
            var factories = await _context.Factory
                .Where(f => f.FactoryCode == factoryCode)   // <-- FILTER
                .Select(f => new { f.FactoryCode, f.FactoryName })
                .ToListAsync();

            ViewBag.Factories = factories;
            ViewBag.CurrentFactoryCode = factoryCode;
            ViewBag.CurrentFactoryName = factories.FirstOrDefault()?.FactoryName ?? factoryCode;

            return View(locations);
        }

        // =========================================
        // GET: Warehouses by Factory
        // Always uses the logged-in factory
        // =========================================
        [HttpGet]
        public async Task<IActionResult> GetWarehousesByFactory(string factoryCode)
        {
            var userFactory = CurrentFactoryCode;

            if (string.IsNullOrEmpty(userFactory))
                return Json(Enumerable.Empty<object>());

            // Block anyone trying to pass a different factory in the URL
            if (!string.IsNullOrEmpty(factoryCode) && factoryCode != userFactory)
                return Json(Enumerable.Empty<object>());

            var warehouses = await _context.WareHouse
                .Where(w => w.FactoryCode == userFactory)
                .Select(w => new { w.WareHouseCode, w.WareHouseName })
                .ToListAsync();

            return Json(warehouses);
        }

        // ==============================
        // POST: Location/Create
        // ==============================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(
            [Bind("WareHouseCode,RackName,ShellName,BinName,ActiveStatus")]
            Location location)
        {
            var factoryCode = CurrentFactoryCode;

            if (string.IsNullOrEmpty(factoryCode))
                return BadRequest("Session expired. Please login again.");

            // Force the factory from the logged-in user (ignore anything posted)
            location.FactoryCode = factoryCode;

            if (string.IsNullOrEmpty(location.WareHouseCode))
                return BadRequest("Warehouse is required.");

            // Warehouse must belong to the user's factory
            var warehouseValid = await _context.WareHouse
                .AnyAsync(w => w.WareHouseCode == location.WareHouseCode &&
                               w.FactoryCode == factoryCode);

            if (!warehouseValid)
                return BadRequest("Selected warehouse does not belong to your factory.");

            // At least one of Rack / Shell / Bin
            if (!location.HasAtLeastOneLocationField())
                return BadRequest("Please provide at least one of the following: Rack Name, Shell Name, or Bin Name.");

            // Clean optional fields
            location.RackName = string.IsNullOrWhiteSpace(location.RackName) ? null : location.RackName.Trim();
            location.ShellName = string.IsNullOrWhiteSpace(location.ShellName) ? null : location.ShellName.Trim();
            location.BinName = string.IsNullOrWhiteSpace(location.BinName) ? null : location.BinName.Trim();

            // Get LAST sequence number from DB
            var lastSequence = await _context.Location
                .Where(l => l.SequenceNumber != null && l.SequenceNumber.StartsWith("L"))
                .OrderByDescending(l => l.SequenceNumber)
                .Select(l => l.SequenceNumber)
                .FirstOrDefaultAsync();

            int nextSequence = 1;

            if (!string.IsNullOrEmpty(lastSequence))
            {
                nextSequence = int.Parse(lastSequence.Substring(1)) + 1;
            }

            var now = DateTime.Now;
            var user = CurrentUser;

            location.SequenceNumber = "L" + nextSequence.ToString("D5");
            location.LastUpdated = now;
            location.CreatedBy = user;
            location.CreatedOn = now;
            location.ModifiedBy = user;
            location.IsDeleted = false;
            location.DeletedBy = null;
            location.DeletedOn = null;

            _context.Location.Add(location);
            await _context.SaveChangesAsync();

            return Ok(new { message = "Location created successfully" });
        }

        // ==============================
        // POST: Location/Edit
        // ==============================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(
            [Bind("LocationID,WareHouseCode,RackName,ShellName,BinName,ActiveStatus")]
            Location location)
        {
            var factoryCode = CurrentFactoryCode;

            if (string.IsNullOrEmpty(factoryCode))
                return BadRequest("Session expired. Please login again.");

            if (string.IsNullOrEmpty(location.WareHouseCode))
                return BadRequest("Warehouse is required.");

            if (!location.HasAtLeastOneLocationField())
                return BadRequest("Please provide at least one of the following: Rack Name, Shell Name, or Bin Name.");

            var existing = await _context.Location.FirstOrDefaultAsync(l => l.LocationID == location.LocationID && !l.IsDeleted);
            if (existing == null)
                return NotFound();

            // Cannot touch another factory's record
            if (existing.FactoryCode != factoryCode)
                return Forbid();

            // Warehouse must belong to the user's factory
            var warehouseValid = await _context.WareHouse
                .AnyAsync(w => w.WareHouseCode == location.WareHouseCode &&
                               w.FactoryCode == factoryCode);

            if (!warehouseValid)
                return BadRequest("Selected warehouse does not belong to your factory.");

            existing.FactoryCode = factoryCode;   // stays locked
            existing.WareHouseCode = location.WareHouseCode;
            existing.RackName = string.IsNullOrWhiteSpace(location.RackName) ? null : location.RackName.Trim();
            existing.ShellName = string.IsNullOrWhiteSpace(location.ShellName) ? null : location.ShellName.Trim();
            existing.BinName = string.IsNullOrWhiteSpace(location.BinName) ? null : location.BinName.Trim();
            existing.ActiveStatus = location.ActiveStatus;
            existing.LastUpdated = DateTime.Now;
            existing.ModifiedBy = CurrentUser;   // <-- who edited

            await _context.SaveChangesAsync();
            return Ok(new { message = "Location updated successfully" });
        }

        // ==============================
        // POST: Location/Delete
        // ==============================
        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var factoryCode = CurrentFactoryCode;

            if (string.IsNullOrEmpty(factoryCode))
                return BadRequest("Session expired. Please login again.");

            var location = await _context.Location.FirstOrDefaultAsync(l => l.LocationID == id && !l.IsDeleted);
            if (location == null)
                return NotFound();

            // Cannot delete another factory's record
            if (location.FactoryCode != factoryCode)
                return Forbid();

            var now = DateTime.Now;
            var user = CurrentUser;

            location.IsDeleted = true;
            location.DeletedBy = user;
            location.DeletedOn = now;
            location.ModifiedBy = user;
            location.LastUpdated = now;

            await _context.SaveChangesAsync();
            return Ok(new { message = "Location deleted successfully" });
        }
    }
}