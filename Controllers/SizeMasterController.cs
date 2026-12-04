using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using OfficeOpenXml;
using System.IO;

namespace StoresManagementSystem.Controllers
{
    public class SizeMasterController : Controller
    {
        private readonly StoresDbContext _context;

        public SizeMasterController(StoresDbContext context)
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

        // Description must be "<SizeCode>-" plus something typed after the dash.
        private static bool DescriptionHasContentAfterSizeCodePrefix(string sizeCode, string description)
        {
            var prefix = (sizeCode ?? "").Trim() + "-";
            var desc = (description ?? "").Trim();
            return desc.StartsWith(prefix) && desc.Length > prefix.Length;
        }

        public async Task<IActionResult> Index()
        {
            var sizeMasters = await _context.SizeMasters
                .Include(s => s.Category)
                .Where(s => !s.IsDeleted)
                .OrderBy(s => s.SizeCode)
                .ToListAsync();

            var categories = await _context.CategoryMaster
                .OrderBy(c => c.CategoryName)
                .ToListAsync();

            ViewData["Categories"] = categories;
            return View(sizeMasters);
        }

        [HttpGet]
        public async Task<IActionResult> Get(int id)
        {
            var size = await _context.SizeMasters
                .Include(s => s.Category)
                .FirstOrDefaultAsync(s => s.SizeID == id && !s.IsDeleted);

            if (size == null)
            {
                return Json(new { success = false, message = "Size not found" });
            }

            return Json(new
            {
                id = size.SizeID,
                sizeCode = size.SizeCode,
                description = size.Description,
                categoryCode = size.CategoryCode,
                categoryName = size.Category?.CategoryName,
                createdBy = size.CreatedBy,
                createdOn = size.CreatedOn,
                modifiedBy = size.ModifiedBy,
                lastUpdated = size.LastUpdated
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([FromForm] SizeMaster sizeMaster)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(sizeMaster.SizeCode))
                {
                    return Json(new { success = false, message = "Size Code is required." });
                }

                if (string.IsNullOrWhiteSpace(sizeMaster.CategoryCode))
                {
                    return Json(new { success = false, message = "Category is required." });
                }

                if (string.IsNullOrWhiteSpace(sizeMaster.Description))
                {
                    return Json(new { success = false, message = "Description is required." });
                }

                if (!DescriptionHasContentAfterSizeCodePrefix(sizeMaster.SizeCode, sizeMaster.Description))
                {
                    return Json(new { success = false, message = $"Please type a description after \"{sizeMaster.SizeCode.Trim()}-\"." });
                }

                var exists = await _context.SizeMasters
                    .AnyAsync(s => s.SizeCode == sizeMaster.SizeCode.Trim() && !s.IsDeleted);

                if (exists)
                {
                    return Json(new { success = false, message = "This Size Code already exists." });
                }

                var now = DateTime.Now;
                var user = CurrentUser;

                sizeMaster.SizeCode = sizeMaster.SizeCode.Trim();
                sizeMaster.CategoryCode = sizeMaster.CategoryCode.Trim();
                sizeMaster.Description = sizeMaster.Description.Trim();
                sizeMaster.LastUpdated = now;
                sizeMaster.CreatedBy = user;
                sizeMaster.CreatedOn = now;
                sizeMaster.ModifiedBy = user;
                sizeMaster.IsDeleted = false;
                sizeMaster.DeletedBy = null;
                sizeMaster.DeletedOn = null;

                _context.SizeMasters.Add(sizeMaster);
                await _context.SaveChangesAsync();

                return Json(new { success = true, message = "Size created successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error creating size: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, [FromForm] SizeMaster sizeMaster)
        {
            try
            {
                if (id != sizeMaster.SizeID)
                {
                    return Json(new { success = false, message = "Invalid size ID." });
                }

                if (string.IsNullOrWhiteSpace(sizeMaster.SizeCode))
                {
                    return Json(new { success = false, message = "Size Code is required." });
                }

                if (string.IsNullOrWhiteSpace(sizeMaster.CategoryCode))
                {
                    return Json(new { success = false, message = "Category is required." });
                }

                if (string.IsNullOrWhiteSpace(sizeMaster.Description))
                {
                    return Json(new { success = false, message = "Description is required." });
                }

                if (!DescriptionHasContentAfterSizeCodePrefix(sizeMaster.SizeCode, sizeMaster.Description))
                {
                    return Json(new { success = false, message = $"Please type a description after \"{sizeMaster.SizeCode.Trim()}-\"." });
                }

                var existingSize = await _context.SizeMasters.FirstOrDefaultAsync(s => s.SizeID == id && !s.IsDeleted);
                if (existingSize == null)
                {
                    return Json(new { success = false, message = "Size not found." });
                }

                var exists = await _context.SizeMasters
                    .AnyAsync(s => s.SizeCode == sizeMaster.SizeCode.Trim() &&
                                   s.SizeID != id && !s.IsDeleted);

                if (exists)
                {
                    return Json(new { success = false, message = "This Size Code already exists." });
                }

                existingSize.SizeCode = sizeMaster.SizeCode.Trim();
                existingSize.CategoryCode = sizeMaster.CategoryCode.Trim();
                existingSize.Description = sizeMaster.Description.Trim();
                existingSize.LastUpdated = DateTime.Now;
                existingSize.ModifiedBy = CurrentUser;   // <-- who edited

                _context.Update(existingSize);
                await _context.SaveChangesAsync();

                return Json(new { success = true, message = "Size updated successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error updating size: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            try
            {
                var size = await _context.SizeMasters.FirstOrDefaultAsync(s => s.SizeID == id && !s.IsDeleted);
                if (size == null)
                {
                    return Json(new { success = false, message = "Size not found." });
                }

                var now = DateTime.Now;
                var user = CurrentUser;

                size.IsDeleted = true;
                size.DeletedBy = user;
                size.DeletedOn = now;
                size.ModifiedBy = user;
                size.LastUpdated = now;

                _context.SizeMasters.Update(size);
                await _context.SaveChangesAsync();

                return Json(new { success = true, message = "Size deleted successfully." });
            }
            catch (DbUpdateException ex)
            {
                if (ex.InnerException != null && ex.InnerException.Message.Contains("FOREIGN KEY"))
                {
                    return Json(new { success = false, message = "Cannot delete this size. It is referenced by other records." });
                }
                return Json(new { success = false, message = "Error deleting size: " + ex.Message });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error deleting size: " + ex.Message });
            }
        }

        // =========================================================
        // Export to Excel - respects the current search + category filter
        // =========================================================
        [HttpGet]
        public async Task<IActionResult> ExportToExcel(string search = "", string category = "")
        {
            var query = _context.SizeMasters
                .Include(s => s.Category)
                .Where(s => !s.IsDeleted)
                .AsNoTracking();

            if (!string.IsNullOrWhiteSpace(category))
                query = query.Where(s => s.CategoryCode == category);

            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                query = query.Where(s =>
                    s.SizeCode.Contains(search) ||
                    (s.Description != null && s.Description.Contains(search)) ||
                    s.CategoryCode.Contains(search) ||
                    (s.Category != null && s.Category.CategoryName.Contains(search)));
            }

            var sizes = await query.OrderBy(s => s.SizeCode).ToListAsync();

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("Sizes");

                worksheet.Cells[1, 1].Value = $"Size List - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 5].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "Size Code";
                worksheet.Cells[2, 2].Value = "Description";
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
                foreach (var s in sizes)
                {
                    worksheet.Cells[row, 1].Value = s.SizeCode;
                    worksheet.Cells[row, 2].Value = s.Description ?? "";
                    worksheet.Cells[row, 3].Value = s.Category?.CategoryName ?? s.CategoryCode;
                    worksheet.Cells[row, 4].Value = s.CreatedBy ?? "-";
                    worksheet.Cells[row, 5].Value = s.ModifiedBy ?? "-";
                    row++;
                }

                worksheet.Cells[1, 1, row - 1, 5].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"Sizes_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }
    }
}