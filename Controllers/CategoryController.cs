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
    public class CategoryController : Controller
    {
        private readonly StoresDbContext _context;

        public CategoryController(StoresDbContext context)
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

        // GET: Category
        public async Task<IActionResult> Index()
        {
            var categories = await _context.CategoryMaster
                .Where(c => !c.IsDeleted)
                .ToListAsync();

            return View(categories);
        }

        // POST: Category/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([Bind("CategoryCode,CategoryName,Description")] Category category)
        {
            if (ModelState.IsValid)
            {
                bool codeExists = await _context.CategoryMaster
                    .AnyAsync(c => c.CategoryCode == category.CategoryCode && !c.IsDeleted);
                if (codeExists)
                    return BadRequest(new { message = "Category code already exists." });

                var now = DateTime.Now;
                var user = CurrentUser;

                category.LastUpdated = now;
                category.CreatedBy = user;
                category.CreatedOn = now;
                category.ModifiedBy = user;
                category.IsDeleted = false;
                category.DeletedBy = null;
                category.DeletedOn = null;

                _context.Add(category);
                await _context.SaveChangesAsync();
                return Ok();
            }
            return BadRequest(ModelState);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit([Bind("CategoryID,CategoryCode,CategoryName,Description")] Category category)
        {
            if (ModelState.IsValid)
            {
                try
                {
                    var existingCategory = await _context.CategoryMaster
                        .FirstOrDefaultAsync(c => c.CategoryID == category.CategoryID && !c.IsDeleted);
                    if (existingCategory != null)
                    {
                        bool codeExists = await _context.CategoryMaster
                            .AnyAsync(c => c.CategoryCode == category.CategoryCode && c.CategoryID != category.CategoryID && !c.IsDeleted);
                        if (codeExists)
                            return BadRequest(new { message = "Category code already exists." });

                        existingCategory.CategoryCode = category.CategoryCode;
                        existingCategory.CategoryName = category.CategoryName;
                        existingCategory.Description = category.Description;
                        existingCategory.LastUpdated = DateTime.Now;
                        existingCategory.ModifiedBy = CurrentUser;   // <-- who edited

                        await _context.SaveChangesAsync();
                        return Ok();
                    }
                    return NotFound();
                }
                catch (DbUpdateConcurrencyException)
                {
                    if (!CategoryExists(category.CategoryID))
                        return NotFound();
                    else
                        throw;
                }
            }
            return BadRequest(ModelState);
        }

        // POST: Category/Delete (SOFT) -> stores DeletedBy = username, row is kept
        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var category = await _context.CategoryMaster.FirstOrDefaultAsync(c => c.CategoryID == id && !c.IsDeleted);
            if (category != null)
            {
                var now = DateTime.Now;
                var user = CurrentUser;

                category.IsDeleted = true;
                category.DeletedBy = user;
                category.DeletedOn = now;
                category.ModifiedBy = user;
                category.LastUpdated = now;

                _context.CategoryMaster.Update(category);
                await _context.SaveChangesAsync();
                return Ok();
            }
            return NotFound();
        }

        private bool CategoryExists(int id)
        {
            return _context.CategoryMaster.Any(e => e.CategoryID == id && !e.IsDeleted);
        }

        // =========================================================
        // Export to Excel - respects the current search filter
        // =========================================================
        [HttpGet]
        public async Task<IActionResult> ExportToExcel(string search = "")
        {
            var query = _context.CategoryMaster.Where(c => !c.IsDeleted).AsNoTracking();

            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                query = query.Where(c => c.CategoryCode.Contains(search) || c.CategoryName.Contains(search));
            }

            var categories = await query.OrderBy(c => c.CategoryName).ToListAsync();

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("Categories");

                worksheet.Cells[1, 1].Value = $"Category List - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 5].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "Category Code";
                worksheet.Cells[2, 2].Value = "Category Name";
                worksheet.Cells[2, 3].Value = "Description";
                worksheet.Cells[2, 4].Value = "Saved By";
                worksheet.Cells[2, 5].Value = "Edited By";

                using (var range = worksheet.Cells[2, 1, 2, 5])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 3;
                foreach (var c in categories)
                {
                    worksheet.Cells[row, 1].Value = c.CategoryCode;
                    worksheet.Cells[row, 2].Value = c.CategoryName;
                    worksheet.Cells[row, 3].Value = c.Description ?? "";
                    worksheet.Cells[row, 4].Value = c.CreatedBy ?? "-";
                    worksheet.Cells[row, 5].Value = c.ModifiedBy ?? "-";
                    row++;
                }

                worksheet.Cells[1, 1, row - 1, 5].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"Categories_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }
    }
}