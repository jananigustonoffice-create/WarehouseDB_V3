using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using OfficeOpenXml;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace StoresManagementSystem.Controllers
{
    public class BuyerController : Controller
    {
        private readonly StoresDbContext _context;

        public BuyerController(StoresDbContext context)
        {
            _context = context;
        }

        // =========================================================
        // Logged-in username used for every Save / Edit / Delete
        // =========================================================
        private string CurrentUser =>
            User?.Identity?.IsAuthenticated == true && !string.IsNullOrWhiteSpace(User.Identity.Name)
                ? User.Identity.Name
                : "SYSTEM";

        // GET: Buyer
        public async Task<IActionResult> Index()
        {
            var buyers = await _context.Buyer
                .Where(b => !b.IsDeleted)
                .ToListAsync();

            return View(buyers);
        }

        // GET: /Buyer/Get/{id}
        [HttpGet]
        public async Task<IActionResult> Get(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return BadRequest(new { success = false, message = "Buyer code is required." });
            }

            var buyer = await _context.Buyer.FirstOrDefaultAsync(b => b.BCode == id && !b.IsDeleted);
            if (buyer == null)
            {
                return NotFound(new { success = false, message = "Buyer not found." });
            }
            return Ok(new { success = true, data = buyer });
        }

        // POST: Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([FromBody] Buyer buyer)
        {
            try
            {
                if (ModelState.IsValid)
                {
                    // Check if buyer code already exists (and is not soft-deleted)
                    var existingBuyer = await _context.Buyer
                        .FirstOrDefaultAsync(b => b.BCode == buyer.BCode && !b.IsDeleted);
                    if (existingBuyer != null)
                    {
                        return Json(new { success = false, message = "Buyer with this code already exists." });
                    }

                    var now = DateTime.Now;
                    var user = CurrentUser;

                    buyer.LastUpdated = now;
                    buyer.CreatedBy = user;
                    buyer.CreatedOn = now;
                    buyer.ModifiedBy = user;
                    buyer.IsDeleted = false;
                    buyer.DeletedBy = null;
                    buyer.DeletedOn = null;

                    _context.Add(buyer);
                    await _context.SaveChangesAsync();
                    return Json(new { success = true, message = "Buyer created successfully.", data = buyer });
                }

                var errors = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage);
                return Json(new { success = false, message = "Invalid buyer data.", errors = errors });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error creating buyer: {ex.Message}" });
            }
        }

        // POST: Edit
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit([FromBody] Buyer buyer)
        {
            try
            {
                if (ModelState.IsValid)
                {
                    var existingBuyer = await _context.Buyer
                        .FirstOrDefaultAsync(b => b.BCode == buyer.BCode && !b.IsDeleted);
                    if (existingBuyer == null)
                    {
                        return Json(new { success = false, message = "Buyer not found." });
                    }

                    var now = DateTime.Now;

                    existingBuyer.BType = buyer.BType;
                    existingBuyer.BName = buyer.BName;
                    existingBuyer.LastUpdated = now;
                    existingBuyer.ModifiedBy = CurrentUser;   // <-- who edited

                    _context.Update(existingBuyer);
                    await _context.SaveChangesAsync();
                    return Json(new { success = true, message = "Buyer updated successfully.", data = existingBuyer });
                }

                var errors = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage);
                return Json(new { success = false, message = "Invalid buyer data.", errors = errors });
            }
            catch (DbUpdateConcurrencyException)
            {
                return Json(new { success = false, message = "The buyer was modified by another user. Please refresh and try again." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error updating buyer: {ex.Message}" });
            }
        }

        // POST: Delete (SOFT) -> stores DeletedBy = username, row is kept
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(string id)
        {
            try
            {
                if (string.IsNullOrEmpty(id))
                {
                    return Json(new { success = false, message = "Buyer code is required." });
                }

                var buyer = await _context.Buyer.FirstOrDefaultAsync(b => b.BCode == id && !b.IsDeleted);
                if (buyer == null)
                {
                    return Json(new { success = false, message = "Buyer not found." });
                }

                // Check if buyer is referenced in other tables
                var hasStyleMasters = await _context.StyleMasters.AnyAsync(s => s.BuyerCode == id);
                var hasMRNs = await _context.MRNMasters.AnyAsync(m => m.BuyerCode == id);

                if (hasStyleMasters || hasMRNs)
                {
                    var references = new List<string>();
                    if (hasStyleMasters) references.Add("style masters");
                    if (hasMRNs) references.Add("MRN records");

                    return Json(new
                    {
                        success = false,
                        message = $"Cannot delete buyer. It is referenced in {string.Join(", ", references)}."
                    });
                }

                var now = DateTime.Now;
                var user = CurrentUser;

                buyer.IsDeleted = true;
                buyer.DeletedBy = user;
                buyer.DeletedOn = now;
                buyer.ModifiedBy = user;
                buyer.LastUpdated = now;

                _context.Buyer.Update(buyer);
                await _context.SaveChangesAsync();

                return Json(new { success = true, message = "Buyer deleted successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error deleting buyer: {ex.Message}" });
            }
        }

        // GET: /Buyer/CheckCode/{code}
        [HttpGet]
        public async Task<IActionResult> CheckCode(string code)
        {
            if (string.IsNullOrEmpty(code))
            {
                return Json(new { exists = false });
            }

            var exists = await _context.Buyer.AnyAsync(b => b.BCode == code && !b.IsDeleted);
            return Json(new { exists });
        }

        // GET: /Buyer/GetBuyerOptions
        [HttpGet]
        public async Task<IActionResult> GetBuyerOptions()
        {
            var buyers = await _context.Buyer
                .Where(b => !b.IsDeleted)
                .OrderBy(b => b.BName)
                .Select(b => new {
                    value = b.BCode,
                    text = $"{b.BName} ({b.BCode})",
                    type = b.BType
                })
                .ToListAsync();

            return Ok(buyers);
        }

        // =========================================================
        // Export to Excel - respects the current search filter
        // =========================================================
        [HttpGet]
        public async Task<IActionResult> ExportToExcel(string search = "")
        {
            var query = _context.Buyer.Where(b => !b.IsDeleted).AsNoTracking();

            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                query = query.Where(b => b.BCode.Contains(search) || b.BName.Contains(search) || b.BType.Contains(search));
            }

            var buyers = await query.OrderBy(b => b.BName).ToListAsync();

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("Buyers");

                worksheet.Cells[1, 1].Value = $"Buyer List - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 5].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "Type";
                worksheet.Cells[2, 2].Value = "Buyer Code";
                worksheet.Cells[2, 3].Value = "Buyer Name";
                worksheet.Cells[2, 4].Value = "Saved By";
                worksheet.Cells[2, 5].Value = "Edited By";

                using (var range = worksheet.Cells[2, 1, 2, 5])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 3;
                foreach (var b in buyers)
                {
                    worksheet.Cells[row, 1].Value = b.BType;
                    worksheet.Cells[row, 2].Value = b.BCode;
                    worksheet.Cells[row, 3].Value = b.BName;
                    worksheet.Cells[row, 4].Value = b.CreatedBy ?? "-";
                    worksheet.Cells[row, 5].Value = b.ModifiedBy ?? "-";
                    row++;
                }

                worksheet.Cells[1, 1, row - 1, 5].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"Buyers_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }
    }
}