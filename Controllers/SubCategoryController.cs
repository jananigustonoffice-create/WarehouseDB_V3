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
    public class SubCategoryController : Controller
    {
        private readonly StoresDbContext _context;

        public SubCategoryController(StoresDbContext context)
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

        // GET: SubCategory
        public async Task<IActionResult> Index()
        {
            var subCategories = await _context.SubCategoryMaster
                .Include(s => s.Category)
                .Where(s => !s.IsDeleted)
                .ToListAsync();

            var categories = await _context.CategoryMaster
                                .Where(c => !c.IsDeleted)
                                .Select(c => new { c.CategoryID, c.CategoryName })
                                .ToListAsync();

            ViewBag.Categories = categories;
            return View(subCategories);
        }


        // POST: SubCategory/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([Bind("SubCategoryCode,SubCategoryName,CategoryID")] SubCategory subCategory)
        {
            if (ModelState.IsValid)
            {
                bool codeExists = await _context.SubCategoryMaster
                    .AnyAsync(s => s.SubCategoryCode == subCategory.SubCategoryCode && !s.IsDeleted);
                if (codeExists)
                    return BadRequest(new { message = "SubCategory code already exists." });

                var now = DateTime.Now;
                var user = CurrentUser;

                subCategory.LastUpdated = now;
                subCategory.CreatedBy = user;
                subCategory.CreatedOn = now;
                subCategory.ModifiedBy = user;
                subCategory.IsDeleted = false;
                subCategory.DeletedBy = null;
                subCategory.DeletedOn = null;

                _context.Add(subCategory);
                await _context.SaveChangesAsync();
                return Ok();
            }
            return BadRequest(ModelState);
        }

        // POST: SubCategory/Edit
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit([Bind("SubCategoryID,SubCategoryCode,SubCategoryName,CategoryID")] SubCategory subCategory)
        {
            if (ModelState.IsValid)
            {
                try
                {
                    var existing = await _context.SubCategoryMaster
                        .FirstOrDefaultAsync(s => s.SubCategoryID == subCategory.SubCategoryID && !s.IsDeleted);
                    if (existing != null)
                    {
                        bool codeExists = await _context.SubCategoryMaster
                            .AnyAsync(s => s.SubCategoryCode == subCategory.SubCategoryCode && s.SubCategoryID != subCategory.SubCategoryID && !s.IsDeleted);
                        if (codeExists)
                            return BadRequest(new { message = "SubCategory code already exists." });

                        existing.SubCategoryCode = subCategory.SubCategoryCode;
                        existing.SubCategoryName = subCategory.SubCategoryName;
                        existing.CategoryID = subCategory.CategoryID;
                        existing.LastUpdated = DateTime.Now;
                        existing.ModifiedBy = CurrentUser;   // <-- who edited
                        await _context.SaveChangesAsync();
                        return Ok();
                    }
                    return NotFound();
                }
                catch (DbUpdateConcurrencyException)
                {
                    if (!_context.SubCategoryMaster.Any(e => e.SubCategoryID == subCategory.SubCategoryID))
                        return NotFound();
                    else
                        throw;
                }
            }
            return BadRequest(ModelState);
        }

        // POST: SubCategory/Delete (SOFT) -> stores DeletedBy = username, row is kept
        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var subCategory = await _context.SubCategoryMaster.FirstOrDefaultAsync(s => s.SubCategoryID == id && !s.IsDeleted);
 
            if (subCategory != null)
            {
                var now = DateTime.Now;
                var user = CurrentUser;

                subCategory.IsDeleted = true;
                subCategory.DeletedBy = user;
                subCategory.DeletedOn = now;
                subCategory.ModifiedBy = user;
                subCategory.LastUpdated = now;

                _context.SubCategoryMaster.Update(subCategory);
                await _context.SaveChangesAsync();
                return Ok();
            }
            return NotFound();
        }

        // =========================================================
        // Export to Excel - respects the current search filter
        // =========================================================
        [HttpGet]
        public async Task<IActionResult> ExportToExcel(string search = "")
        {
            var query = _context.SubCategoryMaster
                .Include(s => s.Category)
                .Where(s => !s.IsDeleted)
                .AsNoTracking();

            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                query = query.Where(s =>
                    s.SubCategoryCode.Contains(search) ||
                    s.SubCategoryName.Contains(search) ||
                    (s.Category != null && s.Category.CategoryName.Contains(search)));
            }

            var subCategories = await query.OrderBy(s => s.SubCategoryName).ToListAsync();

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("SubCategories");

                worksheet.Cells[1, 1].Value = $"SubCategory List - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 5].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "SubCategory Code";
                worksheet.Cells[2, 2].Value = "SubCategory Name";
                worksheet.Cells[2, 3].Value = "Category";
                worksheet.Cells[2, 4].Value = "Saved By";
                worksheet.Cells[2, 5].Value = "Edited By";

                using (var range = worksheet.Cells[2, 1, 2, 5])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 3;
                foreach (var s in subCategories)
                {
                    worksheet.Cells[row, 1].Value = s.SubCategoryCode;
                    worksheet.Cells[row, 2].Value = s.SubCategoryName;
                    worksheet.Cells[row, 3].Value = s.Category?.CategoryName ?? "";
                    worksheet.Cells[row, 4].Value = s.CreatedBy ?? "-";
                    worksheet.Cells[row, 5].Value = s.ModifiedBy ?? "-";
                    row++;
                }

                worksheet.Cells[1, 1, row - 1, 5].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"SubCategories_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }
    }
}