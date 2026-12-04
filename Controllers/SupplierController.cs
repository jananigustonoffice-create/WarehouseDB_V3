using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using OfficeOpenXml;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace StoresManagementSystem.Controllers
{
    public class SupplierController : Controller
    {
        private readonly StoresDbContext _context;

        public SupplierController(StoresDbContext context)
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

        public async Task<IActionResult> Index()
        {
            var suppliers = await _context.Supplier
                .Where(s => !s.IsDeleted)
                .ToListAsync();

            return View(suppliers);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(Supplier supplier)
        {
            if (ModelState.IsValid)
            {
                // Check if supplier code already exists (and is not soft-deleted)
                if (await _context.Supplier.AnyAsync(s => s.SCode == supplier.SCode && !s.IsDeleted))
                {
                    return BadRequest(new { message = "Supplier code already exists." });
                }

                var now = DateTime.Now;
                var user = CurrentUser;

                supplier.LastUpdated = now;
                supplier.CreatedBy = user;
                supplier.CreatedOn = now;
                supplier.ModifiedBy = user;
                supplier.IsDeleted = false;
                supplier.DeletedBy = null;
                supplier.DeletedOn = null;

                _context.Add(supplier);
                await _context.SaveChangesAsync();
                return Ok();
            }
            return BadRequest(ModelState);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(Supplier supplier)
        {
            if (ModelState.IsValid)
            {
                try
                {
                    var existingSupplier = await _context.Supplier
                        .FirstOrDefaultAsync(s => s.SCode == supplier.SCode && !s.IsDeleted);
                    if (existingSupplier == null)
                    {
                        return NotFound();
                    }

                    existingSupplier.SName = supplier.SName;
                    existingSupplier.LastUpdated = DateTime.Now;
                    existingSupplier.ModifiedBy = CurrentUser;   // <-- who edited

                    _context.Update(existingSupplier);
                    await _context.SaveChangesAsync();
                    return Ok();
                }
                catch (DbUpdateConcurrencyException)
                {
                    if (!SupplierExists(supplier.SCode))
                    {
                        return NotFound();
                    }
                    else
                    {
                        throw;
                    }
                }
            }
            return BadRequest(ModelState);
        }

        // DELETE (SOFT) -> stores DeletedBy = username, row is kept
        [HttpDelete]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(string id)
        {
            var supplier = await _context.Supplier.FirstOrDefaultAsync(s => s.SCode == id && !s.IsDeleted);
            if (supplier == null)
            {
                return NotFound();
            }

            var now = DateTime.Now;
            var user = CurrentUser;

            supplier.IsDeleted = true;
            supplier.DeletedBy = user;
            supplier.DeletedOn = now;
            supplier.ModifiedBy = user;
            supplier.LastUpdated = now;

            _context.Supplier.Update(supplier);
            await _context.SaveChangesAsync();
            return Ok();
        }

        private bool SupplierExists(string id)
        {
            return _context.Supplier.Any(e => e.SCode == id && !e.IsDeleted);
        }

        // =========================================================
        // Export to Excel - respects the current search filter
        // =========================================================
        [HttpGet]
        public async Task<IActionResult> ExportToExcel(string search = "")
        {
            var query = _context.Supplier.Where(s => !s.IsDeleted).AsNoTracking();

            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                query = query.Where(s => s.SCode.Contains(search) || s.SName.Contains(search));
            }

            var suppliers = await query.OrderBy(s => s.SName).ToListAsync();

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("Suppliers");

                worksheet.Cells[1, 1].Value = $"Supplier List - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 4].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "Supplier Code";
                worksheet.Cells[2, 2].Value = "Supplier Name";
                worksheet.Cells[2, 3].Value = "Saved By";
                worksheet.Cells[2, 4].Value = "Edited By";

                using (var range = worksheet.Cells[2, 1, 2, 4])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 3;
                foreach (var s in suppliers)
                {
                    worksheet.Cells[row, 1].Value = s.SCode;
                    worksheet.Cells[row, 2].Value = s.SName;
                    worksheet.Cells[row, 3].Value = s.CreatedBy ?? "-";
                    worksheet.Cells[row, 4].Value = s.ModifiedBy ?? "-";
                    row++;
                }

                worksheet.Cells[1, 1, row - 1, 4].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"Suppliers_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }
    }
}