using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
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
    public class StyleMasterController : Controller
    {
        private readonly StoresDbContext _context;

        public StyleMasterController(StoresDbContext context)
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

        // GET: StyleMaster
        public async Task<IActionResult> Index()
        {
            var styles = await _context.StyleMasters
                .Include(s => s.Buyer)
                .Where(s => !s.IsDeleted)
                .ToListAsync();

            ViewData["Buyers"] = await _context.Buyer.ToListAsync();
            ViewData["Items"] = await _context.ItemMaster.ToListAsync();

            return View(styles);
        }

        // GET: StyleMaster/Get/5
        [HttpGet]
        public async Task<IActionResult> Get(int id)
        {
            var style = await _context.StyleMasters
                .FirstOrDefaultAsync(s => s.Id == id && !s.IsDeleted);

            if (style == null)
            {
                return Json(new { success = false, message = "Style not found." });
            }

            return Json(new
            {
                id = style.Id,
                model = style.Model,
                buyerCode = style.BuyerCode,
                itemCodes = style.ItemCodeList,
                createdBy = style.CreatedBy,
                createdOn = style.CreatedOn,
                modifiedBy = style.ModifiedBy,
                lastUpdated = style.LastUpdated
            });
        }

        // GET: StyleMaster/SearchBuyers
        [HttpGet]
        public async Task<IActionResult> SearchBuyers(string term)
        {
            if (string.IsNullOrEmpty(term))
            {
                return Json(new List<object>());
            }

            var buyers = await _context.Buyer
                .Where(b => b.BCode.Contains(term) || b.BName.Contains(term))
                .Select(b => new
                {
                    id = b.BCode,
                    text = $"{b.BCode} - {b.BName}"
                })
                .Take(10)
                .ToListAsync();

            return Json(buyers);
        }

        // GET: StyleMaster/SearchItems
        [HttpGet]
        public async Task<IActionResult> SearchItems(string term)
        {
            if (string.IsNullOrEmpty(term))
            {
                return Json(new List<object>());
            }

            var items = await _context.ItemMaster
                .Where(i => i.ItemCode.Contains(term) || i.ItemName.Contains(term))
                .Select(i => new
                {
                    id = i.ItemCode,
                    text = $"{i.ItemCode} - {i.ItemName}",
                    itemName = i.ItemName,
                    quality = i.Quality ?? "N/A",
                    color = i.Color ?? "N/A",
                    uom = i.UOM ?? "N/A"
                })
                .Take(10)
                .ToListAsync();

            return Json(items);
        }

        // GET: StyleMaster/GetItemDetails (For multiple ItemCodes)
        [HttpGet]
        public async Task<IActionResult> GetItemsDetails([FromQuery] string[] itemCodes)
        {
            if (itemCodes == null || !itemCodes.Any())
            {
                return Json(new { success = false, message = "Item codes are required." });
            }

            var items = await _context.ItemMaster
                .Where(i => itemCodes.Contains(i.ItemCode))
                .ToListAsync();

            if (!items.Any())
            {
                return Json(new { success = false, message = "No items found for the provided codes." });
            }

            var result = items.Select(item => new
            {
                itemCode = item.ItemCode,
                itemName = item.ItemName,
                quality = item.Quality ?? "N/A",
                color = item.Color ?? "N/A",
                uom = item.UOM ?? "N/A"
            });

            return Json(new
            {
                success = true,
                items = result
            });
        }

        // POST: StyleMaster/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([Bind("Model,BuyerCode")] StyleMaster styleMaster, [FromForm] string[] selectedItemCodes)
        {
            ModelState.Remove("Buyer");
            ModelState.Remove("ItemCode");
            ModelState.Remove("ItemCodeList");

            // Combine selected item codes
            if (selectedItemCodes != null && selectedItemCodes.Any())
            {
                styleMaster.ItemCodeList = selectedItemCodes.Distinct().ToList();
            }

            if (ModelState.IsValid)
            {
                // Check for existing style with same Model and BuyerCode
                var existingStyle = await _context.StyleMasters
                    .FirstOrDefaultAsync(s => s.Model == styleMaster.Model && s.BuyerCode == styleMaster.BuyerCode && !s.IsDeleted);

                if (existingStyle != null)
                {
                    return Json(new { success = false, message = "A style with this Model and Buyer already exists." });
                }

                var now = DateTime.Now;
                var user = CurrentUser;

                styleMaster.LastUpdated = now;
                styleMaster.CreatedBy = user;
                styleMaster.CreatedOn = now;
                styleMaster.ModifiedBy = user;
                styleMaster.IsDeleted = false;
                styleMaster.DeletedBy = null;
                styleMaster.DeletedOn = null;

                _context.Add(styleMaster);
                await _context.SaveChangesAsync();
                return Json(new { success = true, message = "Style created successfully." });
            }

            var errors = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage);
            return Json(new { success = false, message = "Validation failed: " + string.Join(", ", errors) });
        }

        // POST: StyleMaster/Edit/5
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, [Bind("Id,Model,BuyerCode")] StyleMaster styleMaster, [FromForm] string[] selectedItemCodes)
        {
            ModelState.Remove("Buyer");
            ModelState.Remove("ItemCode");
            ModelState.Remove("ItemCodeList");

            // Combine selected item codes
            if (selectedItemCodes != null && selectedItemCodes.Any())
            {
                styleMaster.ItemCodeList = selectedItemCodes.Distinct().ToList();
            }

            if (id != styleMaster.Id)
            {
                return Json(new { success = false, message = "Invalid style ID." });
            }

            if (ModelState.IsValid)
            {
                var existingStyle = await _context.StyleMasters
                    .FirstOrDefaultAsync(s => s.Model == styleMaster.Model && s.BuyerCode == styleMaster.BuyerCode && s.Id != id && !s.IsDeleted);

                if (existingStyle != null)
                {
                    return Json(new { success = false, message = "Another style with this Model and Buyer already exists." });
                }

                try
                {
                    var existing = await _context.StyleMasters
                        .FirstOrDefaultAsync(s => s.Id == id && !s.IsDeleted);
                    if (existing == null)
                    {
                        return Json(new { success = false, message = "Style not found." });
                    }

                    existing.Model = styleMaster.Model;
                    existing.BuyerCode = styleMaster.BuyerCode;
                    existing.ItemCode = styleMaster.ItemCode;
                    existing.LastUpdated = DateTime.Now;
                    existing.ModifiedBy = CurrentUser;   // <-- who edited

                    await _context.SaveChangesAsync();
                    return Json(new { success = true, message = "Style updated successfully." });
                }
                catch (DbUpdateConcurrencyException)
                {
                    if (!StyleMasterExists(styleMaster.Id))
                    {
                        return Json(new { success = false, message = "Style not found." });
                    }
                    else
                    {
                        return Json(new { success = false, message = "Concurrency error: The style was modified by another user." });
                    }
                }
            }

            var errors = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage);
            return Json(new { success = false, message = "Validation failed: " + string.Join(", ", errors) });
        }

        // POST: StyleMaster/Delete/5
        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            try
            {
                var styleMaster = await _context.StyleMasters.FirstOrDefaultAsync(s => s.Id == id && !s.IsDeleted);
                if (styleMaster == null)
                {
                    return Json(new { success = false, message = "Style not found." });
                }

                var now = DateTime.Now;
                var user = CurrentUser;

                styleMaster.IsDeleted = true;
                styleMaster.DeletedBy = user;
                styleMaster.DeletedOn = now;
                styleMaster.ModifiedBy = user;
                styleMaster.LastUpdated = now;

                _context.StyleMasters.Update(styleMaster);
                await _context.SaveChangesAsync();
                return Json(new { success = true, message = "Style deleted successfully." });
            }
            catch (DbUpdateException ex)
            {
                if (ex.InnerException != null && ex.InnerException.Message.Contains("REFERENCE constraint"))
                {
                    return Json(new { success = false, message = "Cannot delete this style because it is referenced by other records." });
                }
                return Json(new { success = false, message = "Database error occurred while deleting." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "An unexpected error occurred." });
            }
        }

        private bool StyleMasterExists(int id)
        {
            return _context.StyleMasters.Any(e => e.Id == id && !e.IsDeleted);
        }

        // =========================================================
        // Export to Excel - respects the current search filter
        // =========================================================
        [HttpGet]
        public async Task<IActionResult> ExportToExcel(string search = "")
        {
            var query = _context.StyleMasters
                .Include(s => s.Buyer)
                .Where(s => !s.IsDeleted)
                .AsNoTracking();

            var styles = await query.OrderBy(s => s.Model).ToListAsync();

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                styles = styles.Where(s =>
                    (s.Model != null && s.Model.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (s.ItemCode != null && s.ItemCode.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (s.Buyer != null && s.Buyer.BName != null && s.Buyer.BName.Contains(term, StringComparison.OrdinalIgnoreCase))
                ).ToList();
            }

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("Styles");

                worksheet.Cells[1, 1].Value = $"Style List - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 5].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "Model";
                worksheet.Cells[2, 2].Value = "Item Codes";
                worksheet.Cells[2, 3].Value = "Buyer";
                worksheet.Cells[2, 4].Value = "Saved By";
                worksheet.Cells[2, 5].Value = "Edited By";

                using (var range = worksheet.Cells[2, 1, 2, 5])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 3;
                foreach (var s in styles)
                {
                    worksheet.Cells[row, 1].Value = s.Model;
                    worksheet.Cells[row, 2].Value = s.ItemCode;
                    worksheet.Cells[row, 3].Value = s.Buyer?.BName ?? s.BuyerCode;
                    worksheet.Cells[row, 4].Value = s.CreatedBy ?? "-";
                    worksheet.Cells[row, 5].Value = s.ModifiedBy ?? "-";
                    row++;
                }

                worksheet.Cells[1, 1, row - 1, 5].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"Styles_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }
    }
}