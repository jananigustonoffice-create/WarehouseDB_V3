using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using OfficeOpenXml;
using System.IO;

namespace StoresManagementSystem.Controllers
{
    public class ContainerMasterController : Controller
    {
        private readonly StoresDbContext _context;

        public ContainerMasterController(StoresDbContext context)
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
            var containers = _context.ContainerMasters.Where(c => !c.IsDeleted).ToList();
            return View(containers);
        }

        [HttpGet]
        public IActionResult Get(int id)
        {
            var container = _context.ContainerMasters.FirstOrDefault(c => c.ContainerId == id && !c.IsDeleted);
            if (container == null)
                return Json(new { success = false, message = "Container not found" });

            return Json(new
            {
                containerId = container.ContainerId,
                containerType = container.ContainerType,
                barcodePrefix = container.BarcodePrefix,
                isActive = container.IsActive,
                createdBy = container.CreatedBy,
                createdOn = container.CreatedOn,
                modifiedBy = container.ModifiedBy,
                lastUpdated = container.LastUpdated
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Create(ContainerMaster model)
        {
            if (!ModelState.IsValid)
            {
                var errors = ModelState.Values
                    .SelectMany(v => v.Errors)
                    .Select(e => e.ErrorMessage)
                    .Where(e => !string.IsNullOrEmpty(e));
                return Json(new { success = false, message = string.Join(", ", errors) });
            }

            // Check duplicate
            var exists = _context.ContainerMasters.Any(c => c.ContainerType == model.ContainerType.Trim().ToUpper() && !c.IsDeleted);
            if (exists)
                return Json(new { success = false, message = "Container type already exists" });

            var now = DateTime.Now;
            var user = CurrentUser;

            // Auto-generate barcode prefix
            model.ContainerType = model.ContainerType.Trim().ToUpper();
            model.BarcodePrefix = model.ContainerType + "-";
            model.LastUpdated = now;
            model.CreatedBy = user;
            model.CreatedOn = now;
            model.ModifiedBy = user;
            model.IsDeleted = false;
            model.DeletedBy = null;
            model.DeletedOn = null;

            _context.ContainerMasters.Add(model);
            _context.SaveChanges();

            return Json(new { success = true, message = "Container created successfully" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Edit(ContainerMaster model)
        {
            if (!ModelState.IsValid)
            {
                var errors = ModelState.Values
                    .SelectMany(v => v.Errors)
                    .Select(e => e.ErrorMessage)
                    .Where(e => !string.IsNullOrEmpty(e));
                return Json(new { success = false, message = string.Join(", ", errors) });
            }

            var existing = _context.ContainerMasters.FirstOrDefault(c => c.ContainerId == model.ContainerId && !c.IsDeleted);
            if (existing == null)
                return Json(new { success = false, message = "Container not found" });

            // Check duplicate (exclude current)
            var duplicate = _context.ContainerMasters
                .Any(c => c.ContainerType == model.ContainerType.Trim().ToUpper() && c.ContainerId != model.ContainerId && !c.IsDeleted);
            if (duplicate)
                return Json(new { success = false, message = "Container type already exists" });

            existing.ContainerType = model.ContainerType.Trim().ToUpper();
            existing.BarcodePrefix = existing.ContainerType + "-";
            existing.IsActive = model.IsActive;
            existing.LastUpdated = DateTime.Now;
            existing.ModifiedBy = CurrentUser;   // <-- who edited

            _context.SaveChanges();

            return Json(new { success = true, message = "Container updated successfully" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Delete(int id)
        {
            var container = _context.ContainerMasters.FirstOrDefault(c => c.ContainerId == id && !c.IsDeleted);
            if (container == null)
                return Json(new { success = false, message = "Container not found" });

            var now = DateTime.Now;
            var user = CurrentUser;

            container.IsDeleted = true;
            container.DeletedBy = user;
            container.DeletedOn = now;
            container.ModifiedBy = user;
            container.LastUpdated = now;

            _context.SaveChanges();

            return Json(new { success = true, message = "Container deleted successfully" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult ToggleStatus(int id)
        {
            var container = _context.ContainerMasters.FirstOrDefault(c => c.ContainerId == id && !c.IsDeleted);
            if (container == null)
                return Json(new { success = false, message = "Container not found" });

            container.IsActive = !container.IsActive;
            container.LastUpdated = DateTime.Now;
            container.ModifiedBy = CurrentUser;
            _context.SaveChanges();

            var status = container.IsActive ? "activated" : "deactivated";
            return Json(new { success = true, message = $"Container {status} successfully" });
        }

        // =========================================================
        // Export to Excel - respects the current search + status filter
        // =========================================================
        [HttpGet]
        public IActionResult ExportToExcel(string search = "", string status = "")
        {
            var query = _context.ContainerMasters.Where(c => !c.IsDeleted).AsNoTracking();

            if (status == "active") query = query.Where(c => c.IsActive);
            else if (status == "inactive") query = query.Where(c => !c.IsActive);

            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                query = query.Where(c => c.ContainerType.Contains(search) || c.BarcodePrefix.Contains(search));
            }

            var containers = query.OrderBy(c => c.ContainerType).ToList();

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("Containers");

                worksheet.Cells[1, 1].Value = $"Container List - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 5].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "Container Type";
                worksheet.Cells[2, 2].Value = "Barcode Prefix";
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
                foreach (var c in containers)
                {
                    worksheet.Cells[row, 1].Value = c.ContainerType;
                    worksheet.Cells[row, 2].Value = c.BarcodePrefix;
                    worksheet.Cells[row, 3].Value = c.IsActive ? "Active" : "Inactive";
                    worksheet.Cells[row, 4].Value = c.CreatedBy ?? "-";
                    worksheet.Cells[row, 5].Value = c.ModifiedBy ?? "-";
                    row++;
                }

                worksheet.Cells[1, 1, row - 1, 5].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"Containers_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }
    }
}