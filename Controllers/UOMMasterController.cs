using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using OfficeOpenXml;
using System.IO;

namespace StoresManagementSystem.Controllers
{
    public class UOMMasterController : Controller
    {
        private readonly StoresDbContext _context;

        public UOMMasterController(StoresDbContext context)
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
            var uomList = await _context.UOMMasters
                .Where(u => !u.IsDeleted)
                .OrderBy(u => u.UOMCode)
                .ToListAsync();

            return View(uomList);
        }

        [HttpGet]
        public async Task<IActionResult> Get(int id)
        {
            var uom = await _context.UOMMasters.FirstOrDefaultAsync(u => u.UOMId == id && !u.IsDeleted);

            if (uom == null)
            {
                return Json(new { success = false, message = "UOM not found" });
            }

            return Json(new
            {
                id = uom.UOMId,
                uomCode = uom.UOMCode,
                uomName = uom.UOMName,
                isActive = uom.IsActive,
                createdBy = uom.CreatedBy,
                createdOn = uom.CreatedOn,
                modifiedBy = uom.ModifiedBy,
                lastUpdated = uom.LastUpdated
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([FromForm] UOMMaster uomMaster)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(uomMaster.UOMCode))
                {
                    return Json(new { success = false, message = "UOM Code is required." });
                }

                if (string.IsNullOrWhiteSpace(uomMaster.UOMName))
                {
                    return Json(new { success = false, message = "UOM Name is required." });
                }

                var exists = await _context.UOMMasters
                    .AnyAsync(u => u.UOMCode == uomMaster.UOMCode.Trim() && !u.IsDeleted);

                if (exists)
                {
                    return Json(new { success = false, message = "This UOM Code already exists." });
                }

                var now = DateTime.Now;
                var user = CurrentUser;

                uomMaster.UOMCode = uomMaster.UOMCode.Trim();
                uomMaster.UOMName = uomMaster.UOMName.Trim();
                uomMaster.LastUpdated = now;
                uomMaster.CreatedBy = user;
                uomMaster.CreatedOn = now;
                uomMaster.ModifiedBy = user;
                uomMaster.IsDeleted = false;
                uomMaster.DeletedBy = null;
                uomMaster.DeletedOn = null;

                _context.UOMMasters.Add(uomMaster);
                await _context.SaveChangesAsync();

                return Json(new { success = true, message = "UOM created successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error creating UOM: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, [FromForm] UOMMaster uomMaster)
        {
            try
            {
                if (id != uomMaster.UOMId)
                {
                    return Json(new { success = false, message = "Invalid UOM ID." });
                }

                if (string.IsNullOrWhiteSpace(uomMaster.UOMCode))
                {
                    return Json(new { success = false, message = "UOM Code is required." });
                }

                if (string.IsNullOrWhiteSpace(uomMaster.UOMName))
                {
                    return Json(new { success = false, message = "UOM Name is required." });
                }

                var existingUOM = await _context.UOMMasters.FirstOrDefaultAsync(u => u.UOMId == id && !u.IsDeleted);
                if (existingUOM == null)
                {
                    return Json(new { success = false, message = "UOM not found." });
                }

                var exists = await _context.UOMMasters
                    .AnyAsync(u => u.UOMCode == uomMaster.UOMCode.Trim() && u.UOMId != id && !u.IsDeleted);

                if (exists)
                {
                    return Json(new { success = false, message = "This UOM Code already exists." });
                }

                existingUOM.UOMCode = uomMaster.UOMCode.Trim();
                existingUOM.UOMName = uomMaster.UOMName.Trim();
                existingUOM.IsActive = uomMaster.IsActive;
                existingUOM.LastUpdated = DateTime.Now;
                existingUOM.ModifiedBy = CurrentUser;   // <-- who edited

                _context.Update(existingUOM);
                await _context.SaveChangesAsync();

                return Json(new { success = true, message = "UOM updated successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error updating UOM: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            try
            {
                var uom = await _context.UOMMasters.FirstOrDefaultAsync(u => u.UOMId == id && !u.IsDeleted);
                if (uom == null)
                {
                    return Json(new { success = false, message = "UOM not found." });
                }

                var now = DateTime.Now;
                var user = CurrentUser;

                uom.IsDeleted = true;
                uom.DeletedBy = user;
                uom.DeletedOn = now;
                uom.ModifiedBy = user;
                uom.LastUpdated = now;

                _context.Update(uom);
                await _context.SaveChangesAsync();

                return Json(new { success = true, message = "UOM deleted successfully." });
            }
            catch (DbUpdateException ex)
            {
                if (ex.InnerException != null && ex.InnerException.Message.Contains("FOREIGN KEY"))
                {
                    return Json(new { success = false, message = "Cannot delete this UOM. It is referenced by other records." });
                }
                return Json(new { success = false, message = "Error deleting UOM: " + ex.Message });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error deleting UOM: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleStatus(int id)
        {
            try
            {
                var uom = await _context.UOMMasters.FirstOrDefaultAsync(u => u.UOMId == id && !u.IsDeleted);
                if (uom == null)
                {
                    return Json(new { success = false, message = "UOM not found." });
                }

                uom.IsActive = !uom.IsActive;
                uom.LastUpdated = DateTime.Now;
                uom.ModifiedBy = CurrentUser;

                _context.Update(uom);
                await _context.SaveChangesAsync();

                var statusText = uom.IsActive ? "activated" : "deactivated";
                return Json(new { success = true, message = "UOM " + statusText + " successfully.", isActive = uom.IsActive });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error updating status: " + ex.Message });
            }
        }

        // =========================================================
        // Export to Excel - respects the current search + status filter
        // =========================================================
        [HttpGet]
        public async Task<IActionResult> ExportToExcel(string search = "", string status = "")
        {
            var query = _context.UOMMasters.Where(u => !u.IsDeleted).AsNoTracking();

            if (status == "active") query = query.Where(u => u.IsActive);
            else if (status == "inactive") query = query.Where(u => !u.IsActive);

            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                query = query.Where(u => u.UOMCode.Contains(search) || u.UOMName.Contains(search));
            }

            var uomList = await query.OrderBy(u => u.UOMCode).ToListAsync();

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("UOMs");

                worksheet.Cells[1, 1].Value = $"UOM List - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 5].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "UOM Code";
                worksheet.Cells[2, 2].Value = "UOM Name";
                worksheet.Cells[2, 3].Value = "Status";
                worksheet.Cells[2, 4].Value = "Saved By";
                worksheet.Cells[2, 5].Value = "Edited By";

                using (var range = worksheet.Cells[2, 1, 2, 5])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 3;
                foreach (var u in uomList)
                {
                    worksheet.Cells[row, 1].Value = u.UOMCode;
                    worksheet.Cells[row, 2].Value = u.UOMName;
                    worksheet.Cells[row, 3].Value = u.IsActive ? "Active" : "Inactive";
                    worksheet.Cells[row, 4].Value = u.CreatedBy ?? "-";
                    worksheet.Cells[row, 5].Value = u.ModifiedBy ?? "-";
                    row++;
                }

                worksheet.Cells[1, 1, row - 1, 5].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"UOMs_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }
    }
}