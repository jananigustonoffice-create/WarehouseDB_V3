using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using OfficeOpenXml;
using System.IO;

namespace StoresManagementSystem.Controllers
{
    public class ColorMasterController : Controller
    {
        private readonly StoresDbContext _context;

        public ColorMasterController(StoresDbContext context)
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

        public IActionResult Index()
        {
            var colors = _context.ColorMasters.Where(c => !c.IsDeleted).ToList();
            return View(colors);
        }

        [HttpGet]
        public IActionResult Get(int id)
        {
            var color = _context.ColorMasters.FirstOrDefault(c => c.ColorId == id && !c.IsDeleted);
            if (color == null)
                return Json(new { success = false, message = "Color not found" });

            return Json(new
            {
                colorId = color.ColorId,
                colorCode = color.ColorCode,
                colorName = color.ColorName,
                shortName = color.ShortName,
                isActive = color.IsActive,
                createdBy = color.CreatedBy,
                createdOn = color.CreatedOn,
                modifiedBy = color.ModifiedBy,
                lastUpdated = color.LastUpdated
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Create(ColorMaster model)
        {
            if (!ModelState.IsValid)
            {
                var errors = ModelState.Values
                    .SelectMany(v => v.Errors)
                    .Select(e => e.ErrorMessage)
                    .Where(e => !string.IsNullOrEmpty(e));
                return Json(new { success = false, message = string.Join(", ", errors) });
            }

            // ✅ Convert empty string to null
            if (string.IsNullOrWhiteSpace(model.ShortName))
                model.ShortName = null;

            var exists = _context.ColorMasters.Any(c => c.ColorCode == model.ColorCode.Trim().ToUpper() && !c.IsDeleted);
            if (exists)
                return Json(new { success = false, message = "Color code already exists" });

            var now = DateTime.Now;
            var user = CurrentUser;

            model.ColorCode = model.ColorCode.Trim().ToUpper();
            model.ColorName = model.ColorName.Trim();
            model.LastUpdated = now;
            model.CreatedBy = user;
            model.CreatedOn = now;
            model.ModifiedBy = user;
            model.IsDeleted = false;
            model.DeletedBy = null;
            model.DeletedOn = null;

            _context.ColorMasters.Add(model);
            _context.SaveChanges();

            return Json(new { success = true, message = "Color created successfully" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Edit(ColorMaster model)
        {
            if (!ModelState.IsValid)
            {
                var errors = ModelState.Values
                    .SelectMany(v => v.Errors)
                    .Select(e => e.ErrorMessage)
                    .Where(e => !string.IsNullOrEmpty(e));
                return Json(new { success = false, message = string.Join(", ", errors) });
            }

            var existing = _context.ColorMasters.FirstOrDefault(c => c.ColorId == model.ColorId && !c.IsDeleted);
            if (existing == null)
                return Json(new { success = false, message = "Color not found" });

            var duplicate = _context.ColorMasters
                .Any(c => c.ColorCode == model.ColorCode.Trim().ToUpper() && c.ColorId != model.ColorId && !c.IsDeleted);
            if (duplicate)
                return Json(new { success = false, message = "Color code already exists" });

            existing.ColorCode = model.ColorCode.Trim().ToUpper();
            existing.ColorName = model.ColorName.Trim();

            // ✅ Convert empty string to null
            existing.ShortName = string.IsNullOrWhiteSpace(model.ShortName) ? null : model.ShortName.Trim();

            existing.IsActive = model.IsActive;
            existing.LastUpdated = DateTime.Now;
            existing.ModifiedBy = CurrentUser;   // <-- who edited

            _context.SaveChanges();

            return Json(new { success = true, message = "Color updated successfully" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Delete(int id)
        {
            var color = _context.ColorMasters.FirstOrDefault(c => c.ColorId == id && !c.IsDeleted);
            if (color == null)
                return Json(new { success = false, message = "Color not found" });

            var now = DateTime.Now;
            var user = CurrentUser;

            color.IsDeleted = true;
            color.DeletedBy = user;
            color.DeletedOn = now;
            color.ModifiedBy = user;
            color.LastUpdated = now;

            _context.SaveChanges();

            return Json(new { success = true, message = "Color deleted successfully" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult ToggleStatus(int id)
        {
            var color = _context.ColorMasters.FirstOrDefault(c => c.ColorId == id && !c.IsDeleted);
            if (color == null)
                return Json(new { success = false, message = "Color not found" });

            color.IsActive = !color.IsActive;
            color.LastUpdated = DateTime.Now;
            color.ModifiedBy = CurrentUser;
            _context.SaveChanges();

            var status = color.IsActive ? "activated" : "deactivated";
            return Json(new { success = true, message = $"Color {status} successfully" });
        }

        // =========================================================
        // Export to Excel - respects the current search + status filter
        // =========================================================
        [HttpGet]
        public IActionResult ExportToExcel(string search = "", string status = "")
        {
            var query = _context.ColorMasters.Where(c => !c.IsDeleted).AsNoTracking();

            if (status == "active") query = query.Where(c => c.IsActive);
            else if (status == "inactive") query = query.Where(c => !c.IsActive);

            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                query = query.Where(c =>
                    c.ColorCode.Contains(search) ||
                    c.ColorName.Contains(search) ||
                    (c.ShortName != null && c.ShortName.Contains(search)));
            }

            var colors = query.OrderBy(c => c.ColorName).ToList();

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("Colors");

                worksheet.Cells[1, 1].Value = $"Color List - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 6].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "Color Code";
                worksheet.Cells[2, 2].Value = "Color Name";
                worksheet.Cells[2, 3].Value = "Short Name";
                worksheet.Cells[2, 4].Value = "Status";
                worksheet.Cells[2, 5].Value = "Saved By";
                worksheet.Cells[2, 6].Value = "Edited By";

                using (var range = worksheet.Cells[2, 1, 2, 6])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 3;
                foreach (var c in colors)
                {
                    worksheet.Cells[row, 1].Value = c.ColorCode;
                    worksheet.Cells[row, 2].Value = c.ColorName;
                    worksheet.Cells[row, 3].Value = c.ShortName ?? "";
                    worksheet.Cells[row, 4].Value = c.IsActive ? "Active" : "Inactive";
                    worksheet.Cells[row, 5].Value = c.CreatedBy ?? "-";
                    worksheet.Cells[row, 6].Value = c.ModifiedBy ?? "-";
                    row++;
                }

                worksheet.Cells[1, 1, row - 1, 6].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"Colors_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }
    }
}