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
    public class ItemMasterController : Controller
    {
        private readonly StoresDbContext _context;

        public ItemMasterController(StoresDbContext context)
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

        // =================================================================
        // Index – returns the main view
        // =================================================================
        public async Task<IActionResult> Index()
        {
            var categories = await _context.CategoryMaster
                .Select(c => new { c.CategoryID, c.CategoryName })
                .ToListAsync();

            ViewBag.Categories = categories;
            return View();
        }

        // =================================================================
        // GetItems – server‑side pagination with quantities
        // =================================================================
        [HttpGet]
        public async Task<IActionResult> GetItems(int page = 1, int pageSize = 10, string search = "", string itemType = "")
        {
            try
            {
                // NOTE: Category/SubCategory are looked up separately (not via
                // .Include()) because CategoryID/SubCategoryID are non-nullable
                // ints, which makes EF Core treat that relationship as required
                // and generate an INNER JOIN. Thousands of items have a
                // CategoryID/SubCategoryID left over from a category that was
                // later deleted (orphaned FK) - an INNER JOIN silently drops
                // those rows from the results entirely (while CountAsync still
                // counts them, since it doesn't need the join), so the item
                // just vanishes from search/list even though it's active.
                var query = _context.ItemMaster
                    .Where(i => !i.IsDeleted)
                    .AsNoTracking();

                if (!string.IsNullOrWhiteSpace(search))
                {
                    search = search.Trim();
                    query = query.Where(i => i.ItemName.Contains(search) || i.ItemCode.Contains(search));
                }

                if (!string.IsNullOrWhiteSpace(itemType))
                {
                    query = query.Where(i => i.ItemType == itemType);
                }

                int totalCount = await query.CountAsync();

                var items = await query
                    .OrderBy(i => i.ItemID)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToListAsync();

                var itemIds = items.Select(i => i.ItemID).ToList();
                var itemCodes = items.Select(i => i.ItemCode).ToList();

                var categoryIds = items.Select(i => i.CategoryID).Distinct().ToList();
                var subCategoryIds = items.Select(i => i.SubCategoryID).Distinct().ToList();

                var categoryLookup = await _context.CategoryMaster
                    .Where(c => categoryIds.Contains(c.CategoryID))
                    .AsNoTracking()
                    .ToDictionaryAsync(c => c.CategoryID, c => c.CategoryName);

                var subCategoryLookup = await _context.SubCategoryMaster
                    .Where(s => subCategoryIds.Contains(s.SubCategoryID))
                    .AsNoTracking()
                    .ToDictionaryAsync(s => s.SubCategoryID, s => s.SubCategoryName);

                // Quantities from InvoiceItemDetails (Fabric)
                var invoiceItems = await _context.InvoiceItemDetails
                    .Where(ii => itemIds.Contains(ii.ItemID))
                    .AsNoTracking()
                    .ToListAsync();

                // Quantities from AccessoriesDetails (matched by ItemCode)
                var accessoriesItems = await _context.AccessoriesDetails
                    .Where(a => itemCodes.Contains(a.ItemCode))
                    .AsNoTracking()
                    .ToListAsync();

                var result = items.Select(item =>
                {
                    // ----- Invoice quantities -----
                    var matchedInv = invoiceItems.Where(ii =>
                        ii.ItemID == item.ItemID &&
                        ii.Quality == item.Quality &&
                        ii.Colour == item.Color
                    ).ToList();

                    decimal invoiceTotal = 0, invoiceIssued = 0, invoiceReturn = 0;
                    foreach (var inv in matchedInv)
                    {
                        if (item.UOM == "KG" || item.UOM == "Gallon" || item.UOM == "Barrel")
                            invoiceTotal += inv.NetWeightKG ?? 0;
                        else
                            invoiceTotal += inv.QtyMTS ?? 0;

                        invoiceIssued += ParseDecimal(inv.IssueQty);
                        invoiceReturn += ParseDecimal(inv.ReturnQty);
                    }

                    // ----- Accessories quantities -----
                    var matchedAcc = accessoriesItems.Where(a => a.ItemCode == item.ItemCode).ToList();
                    decimal accTotal = matchedAcc.Sum(a => a.Qty);
                    decimal accIssued = matchedAcc.Sum(a => ParseDecimal(a.IssuQty));

                    // ----- Combined totals -----
                    decimal totalQty = invoiceTotal + accTotal;
                    decimal issuedQty = invoiceIssued + accIssued;
                    decimal returnQty = invoiceReturn;
                    decimal availableQty = totalQty - issuedQty + returnQty;

                    return new
                    {
                        item.ItemID,
                        item.ActiveStatus,
                        item.ItemCode,
                        item.ItemName,
                        item.ItemType,
                        CategoryName = categoryLookup.TryGetValue(item.CategoryID, out var catName) ? catName : "",
                        SubCategoryName = subCategoryLookup.TryGetValue(item.SubCategoryID, out var subCatName) ? subCatName : "",
                        item.Quality,
                        item.Color,
                        item.UOM,
                        item.SecondaryUOM,
                        TotalQty = totalQty,
                        IssuedQty = issuedQty,
                        ReturnQty = returnQty,
                        AvailableQty = availableQty,
                        // breakdown for debugging if needed
                        FabricTotalQty = invoiceTotal,
                        FabricIssuedQty = invoiceIssued,
                        AccessoriesTotalQty = accTotal,
                        AccessoriesIssuedQty = accIssued,
                        item.CreatedBy,
                        item.CreatedOn,
                        item.ModifiedBy,
                        item.LastUpdated
                    };
                }).ToList();

                return Ok(new { success = true, items = result, totalCount });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // =================================================================
        // ExportToExcel – exports all matching items with a date header
        // =================================================================
        [HttpGet]
        public async Task<IActionResult> ExportToExcel(string search = "", string itemType = "")
        {
            try
            {
                // 1. Build query (same as GetItems but without pagination)
                // NOTE: Category/SubCategory looked up separately, not via
                // .Include() - see the comment in GetItems for why an
                // .Include() here would silently drop items with an orphaned
                // CategoryID/SubCategoryID (a deleted category/subcategory).
                var query = _context.ItemMaster
                    .Where(i => !i.IsDeleted)
                    .AsNoTracking();

                if (!string.IsNullOrWhiteSpace(search))
                {
                    search = search.Trim();
                    query = query.Where(i => i.ItemName.Contains(search) || i.ItemCode.Contains(search));
                }

                if (!string.IsNullOrWhiteSpace(itemType))
                {
                    query = query.Where(i => i.ItemType == itemType);
                }

                // 2. Fetch all items
                var items = await query.OrderBy(i => i.ItemID).ToListAsync();

                var itemIds = items.Select(i => i.ItemID).ToList();
                var itemCodes = items.Select(i => i.ItemCode).ToList();

                var categoryIds = items.Select(i => i.CategoryID).Distinct().ToList();
                var subCategoryIds = items.Select(i => i.SubCategoryID).Distinct().ToList();

                var categoryLookup = await _context.CategoryMaster
                    .Where(c => categoryIds.Contains(c.CategoryID))
                    .AsNoTracking()
                    .ToDictionaryAsync(c => c.CategoryID, c => c.CategoryName);

                var subCategoryLookup = await _context.SubCategoryMaster
                    .Where(s => subCategoryIds.Contains(s.SubCategoryID))
                    .AsNoTracking()
                    .ToDictionaryAsync(s => s.SubCategoryID, s => s.SubCategoryName);

                // 3. Get quantities
                var invoiceItems = await _context.InvoiceItemDetails
                    .Where(ii => itemIds.Contains(ii.ItemID))
                    .AsNoTracking()
                    .ToListAsync();

                var accessoriesItems = await _context.AccessoriesDetails
                    .Where(a => itemCodes.Contains(a.ItemCode))
                    .AsNoTracking()
                    .ToListAsync();

                // 4. Build data rows
                var dataRows = items.Select(item =>
                {
                    // Invoice
                    var matchedInv = invoiceItems.Where(ii =>
                        ii.ItemID == item.ItemID &&
                        ii.Quality == item.Quality &&
                        ii.Colour == item.Color
                    ).ToList();

                    decimal invTotal = 0, invIssued = 0, invReturn = 0;
                    foreach (var inv in matchedInv)
                    {
                        if (item.UOM == "KG" || item.UOM == "Gallon" || item.UOM == "Barrel")
                            invTotal += inv.NetWeightKG ?? 0;
                        else
                            invTotal += inv.QtyMTS ?? 0;

                        invIssued += ParseDecimal(inv.IssueQty);
                        invReturn += ParseDecimal(inv.ReturnQty);
                    }

                    // Accessories
                    var matchedAcc = accessoriesItems.Where(a => a.ItemCode == item.ItemCode).ToList();
                    decimal accTotal = matchedAcc.Sum(a => a.Qty);
                    decimal accIssued = matchedAcc.Sum(a => ParseDecimal(a.IssuQty));

                    decimal totalQty = invTotal + accTotal;
                    decimal issuedQty = invIssued + accIssued;
                    decimal returnQty = invReturn;
                    decimal availableQty = totalQty - issuedQty + returnQty;

                    return new
                    {
                        ItemCode = item.ItemCode,
                        ItemName = item.ItemName,
                        ItemType = item.ItemType ?? "",
                        Category = categoryLookup.TryGetValue(item.CategoryID, out var catName) ? catName : "",
                        SubCategory = subCategoryLookup.TryGetValue(item.SubCategoryID, out var subCatName) ? subCatName : "",
                        Quality = item.Quality ?? "",
                        Color = item.Color ?? "",
                        UOM = item.UOM ?? "",
                        SecondaryUOM = item.SecondaryUOM ?? "",
                        TotalQty = totalQty,
                        IssuedQty = issuedQty,
                        ReturnQty = returnQty,
                        AvailableQty = availableQty,
                        ActiveStatus = item.ActiveStatus ? "Active" : "Inactive"
                    };
                }).ToList();

                // 5. Generate Excel using EPPlus
                using (var package = new ExcelPackage())
                {
                    var worksheet = package.Workbook.Worksheets.Add("Item Inventory");

                    // --- Title row with date ---
                    worksheet.Cells[1, 1].Value = $"Item Inventory Report - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                    worksheet.Cells[1, 1, 1, 14].Merge = true;
                    worksheet.Cells[1, 1].Style.Font.Bold = true;
                    worksheet.Cells[1, 1].Style.Font.Size = 14;
                    worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                    // --- Headers (row 2) ---
                    worksheet.Cells[2, 1].Value = "Item Code";
                    worksheet.Cells[2, 2].Value = "Item Name";
                    worksheet.Cells[2, 3].Value = "Item Type";
                    worksheet.Cells[2, 4].Value = "Category";
                    worksheet.Cells[2, 5].Value = "SubCategory";
                    worksheet.Cells[2, 6].Value = "Quality";
                    worksheet.Cells[2, 7].Value = "Color";
                    worksheet.Cells[2, 8].Value = "Receiving UOM";
                    worksheet.Cells[2, 9].Value = "Issuing UOM";
                    worksheet.Cells[2, 10].Value = "Total Qty";
                    worksheet.Cells[2, 11].Value = "Issued Qty";
                    worksheet.Cells[2, 12].Value = "Return Qty";
                    worksheet.Cells[2, 13].Value = "Available Qty";
                    worksheet.Cells[2, 14].Value = "Status";

                    using (var range = worksheet.Cells[2, 1, 2, 14])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                    }

                    // --- Data rows (start at row 3) ---
                    int row = 3;
                    foreach (var item in dataRows)
                    {
                        worksheet.Cells[row, 1].Value = item.ItemCode;
                        worksheet.Cells[row, 2].Value = item.ItemName;
                        worksheet.Cells[row, 3].Value = item.ItemType;
                        worksheet.Cells[row, 4].Value = item.Category;
                        worksheet.Cells[row, 5].Value = item.SubCategory;
                        worksheet.Cells[row, 6].Value = item.Quality;
                        worksheet.Cells[row, 7].Value = item.Color;
                        worksheet.Cells[row, 8].Value = item.UOM;
                        worksheet.Cells[row, 9].Value = item.SecondaryUOM;
                        worksheet.Cells[row, 10].Value = item.TotalQty;
                        worksheet.Cells[row, 11].Value = item.IssuedQty;
                        worksheet.Cells[row, 12].Value = item.ReturnQty;
                        worksheet.Cells[row, 13].Value = item.AvailableQty;
                        worksheet.Cells[row, 14].Value = item.ActiveStatus;
                        row++;
                    }

                    worksheet.Cells[1, 1, row - 1, 14].AutoFitColumns();

                    // 6. Return file with timestamp
                    var stream = new MemoryStream();
                    package.SaveAs(stream);
                    stream.Position = 0;
                    string fileName = $"ItemInventory_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                    return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
                }
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // =================================================================
        // Helper – parse nvarchar quantities safely
        // =================================================================
        private decimal ParseDecimal(string qtyString)
        {
            if (string.IsNullOrWhiteSpace(qtyString)) return 0;
            return decimal.TryParse(qtyString.Trim(), out decimal result) ? result : 0;
        }

        // =================================================================
        // GetAccessoriesItemSummary – Accessories-only item code summary
        // (Received / Update / Issue / Hold / Reject / Balance Qty), same
        // rules as the Accessories Inventory Status "All Inventory" tab:
        //   Received Qty = every row's own Qty, parent + split children.
        //   Update Qty   = every row's own UpdateQty when it's a real
        //                  non-zero value, else that row's own Qty.
        //   Hold/Reject  = rows whose LocationRefNo points at a Location
        //                  whose Rack is literally named "Hold"/"Reject".
        //   Return Qty   = AccessoriesReturns for the item code (no barcode).
        //   Balance Qty  = Update Qty - (Hold + Reject + (Issue Qty - Return Qty)).
        // Fabric items have no equivalent (no UpdateQty column, no clean
        // Hold/Reject status) - they stay on the existing GetItems/
        // ExportToExcel action, filtered to itemType=Fabric.
        // =================================================================
        [HttpGet]
        public async Task<IActionResult> GetAccessoriesItemSummary(int page = 1, int pageSize = 10, string search = "")
        {
            try
            {
                var query = _context.ItemMaster
                    .Where(i => !i.IsDeleted && i.ItemType == "Accessories")
                    .AsNoTracking();

                if (!string.IsNullOrWhiteSpace(search))
                {
                    search = search.Trim();
                    query = query.Where(i => i.ItemName.Contains(search) || i.ItemCode.Contains(search));
                }

                int totalCount = await query.CountAsync();

                var items = await query
                    .OrderBy(i => i.ItemID)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToListAsync();

                var result = await BuildAccessoriesItemSummaryRows(items);

                return Ok(new { success = true, items = result, totalCount });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // Shared row-building logic for GetAccessoriesItemSummary and its Excel
        // export, so the two never drift apart.
        private async Task<List<object>> BuildAccessoriesItemSummaryRows(List<ItemMaster> items)
        {
            var itemCodes = items.Select(i => i.ItemCode).ToList();

            var categoryIds = items.Select(i => i.CategoryID).Distinct().ToList();
            var subCategoryIds = items.Select(i => i.SubCategoryID).Distinct().ToList();

            var categoryLookup = await _context.CategoryMaster
                .Where(c => categoryIds.Contains(c.CategoryID))
                .AsNoTracking()
                .ToDictionaryAsync(c => c.CategoryID, c => c.CategoryName);

            var subCategoryLookup = await _context.SubCategoryMaster
                .Where(s => subCategoryIds.Contains(s.SubCategoryID))
                .AsNoTracking()
                .ToDictionaryAsync(s => s.SubCategoryID, s => s.SubCategoryName);

            var accessoriesItems = await _context.AccessoriesDetails
                .Where(a => itemCodes.Contains(a.ItemCode))
                .AsNoTracking()
                .ToListAsync();

            // Location isn't a proper FK on AccessoriesDetails (LocationRefNo is
            // just a string matched to Location.SequenceNumber) - same pattern
            // as InvoiceSummaryController / Accessoriesinventorystatuscontroller.
            var refNos = accessoriesItems
                .Where(a => !string.IsNullOrWhiteSpace(a.LocationRefNo))
                .Select(a => a.LocationRefNo.Trim())
                .Distinct()
                .ToList();
            var locations = refNos.Count > 0
                ? await _context.Location.Where(l => refNos.Contains(l.SequenceNumber)).ToListAsync()
                : new List<StoresManagementSystem.Models.Location>();
            var locByRef = locations
                .Where(l => !string.IsNullOrWhiteSpace(l.SequenceNumber))
                .GroupBy(l => l.SequenceNumber.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            decimal BaseQty(AccessoriesDetail a)
            {
                var update = ParseDecimal(a.UpdateQty);
                // Split parent (NoCount > 0): Update Qty is what's left after
                // splitting, so 0 there is a real 0 - not "never counted".
                return update > 0 || (a.NoCount ?? 0) > 0 ? update : a.Qty;
            }

            // Returned qty (Module Management > Return) is recorded by Item Code
            // only - no barcode - and added to Balance. All factories.
            // Returns with their own new barcode are already counted as stock.
            var returnByItem = (await _context.AccessoriesReturns
                    .Where(r => itemCodes.Contains(r.ItemCode) && r.ReturnBarcode == null)
                    .GroupBy(r => r.ItemCode)
                    .Select(g => new { ItemCode = g.Key, Qty = g.Sum(r => r.ReturnQty) })
                    .ToListAsync())
                .GroupBy(r => r.ItemCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Sum(r => r.Qty), StringComparer.OrdinalIgnoreCase);

            bool IsHold(AccessoriesDetail a) =>
                !string.IsNullOrWhiteSpace(a.LocationRefNo)
                && locByRef.TryGetValue(a.LocationRefNo.Trim(), out var loc)
                && string.Equals((loc.RackName ?? "").Trim(), "Hold", StringComparison.OrdinalIgnoreCase);

            bool IsReject(AccessoriesDetail a) =>
                !string.IsNullOrWhiteSpace(a.LocationRefNo)
                && locByRef.TryGetValue(a.LocationRefNo.Trim(), out var loc)
                && string.Equals((loc.RackName ?? "").Trim(), "Reject", StringComparison.OrdinalIgnoreCase);

            return items.Select(item =>
            {
                var matched = accessoriesItems.Where(a => a.ItemCode == item.ItemCode).ToList();

                decimal receivedQty = matched.Sum(a => a.Qty);
                decimal updateQty = matched.Sum(a => BaseQty(a));
                decimal issueQty = matched.Sum(a => ParseDecimal(a.IssuQty));
                decimal holdQty = matched.Where(IsHold).Sum(a => BaseQty(a));
                decimal rejectQty = matched.Where(IsReject).Sum(a => BaseQty(a));
                decimal returnQty = returnByItem.TryGetValue((item.ItemCode ?? "").Trim(), out var rq) ? rq : 0m;
                decimal balanceQty = updateQty - (holdQty + rejectQty + (issueQty - returnQty));

                return (object)new
                {
                    item.ItemID,
                    item.ActiveStatus,
                    item.ItemCode,
                    item.ItemName,
                    CategoryName = categoryLookup.TryGetValue(item.CategoryID, out var catName) ? catName : "",
                    SubCategoryName = subCategoryLookup.TryGetValue(item.SubCategoryID, out var subCatName) ? subCatName : "",
                    item.UOM,
                    ReceivedQty = receivedQty,
                    UpdateQty = updateQty,
                    IssueQty = issueQty,
                    HoldQty = holdQty,
                    RejectQty = rejectQty,
                    ReturnQty = returnQty,
                    BalanceQty = balanceQty,
                    item.CreatedBy,
                    item.CreatedOn,
                    item.ModifiedBy,
                    item.LastUpdated
                };
            }).ToList();
        }

        // =================================================================
        // ExportAccessoriesItemSummaryToExcel – same rows as
        // GetAccessoriesItemSummary, unpaginated, as a real .xlsx file.
        // =================================================================
        [HttpGet]
        public async Task<IActionResult> ExportAccessoriesItemSummaryToExcel(string search = "")
        {
            try
            {
                var query = _context.ItemMaster
                    .Where(i => !i.IsDeleted && i.ItemType == "Accessories")
                    .AsNoTracking();

                if (!string.IsNullOrWhiteSpace(search))
                {
                    search = search.Trim();
                    query = query.Where(i => i.ItemName.Contains(search) || i.ItemCode.Contains(search));
                }

                var items = await query.OrderBy(i => i.ItemID).ToListAsync();
                var rows = await BuildAccessoriesItemSummaryRows(items);

                ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

                using (var package = new ExcelPackage())
                {
                    var ws = package.Workbook.Worksheets.Add("Accessories Item Summary");

                    ws.Cells[1, 1].Value = $"Accessories Item Code Summary - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                    ws.Cells[1, 1, 1, 10].Merge = true;
                    ws.Cells[1, 1].Style.Font.Bold = true;
                    ws.Cells[1, 1].Style.Font.Size = 14;
                    ws.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                    ws.Cells[2, 1].Value = "Item Code";
                    ws.Cells[2, 2].Value = "Item Name";
                    ws.Cells[2, 3].Value = "UOM";
                    ws.Cells[2, 4].Value = "Received Qty";
                    ws.Cells[2, 5].Value = "Update Qty";
                    ws.Cells[2, 6].Value = "Issue Qty";
                    ws.Cells[2, 7].Value = "Hold Qty";
                    ws.Cells[2, 8].Value = "Reject Qty";
                    ws.Cells[2, 9].Value = "Return Qty";
                    ws.Cells[2, 10].Value = "Balance Qty";

                    using (var range = ws.Cells[2, 1, 2, 10])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                    }

                    int row = 3;
                    decimal receivedTotal = 0, updateTotal = 0, issueTotal = 0, holdTotal = 0, rejectTotal = 0, returnTotal = 0, balanceTotal = 0;
                    foreach (dynamic r in rows)
                    {
                        ws.Cells[row, 1].Value = r.ItemCode;
                        ws.Cells[row, 2].Value = r.ItemName;
                        ws.Cells[row, 3].Value = r.UOM;
                        ws.Cells[row, 4].Value = r.ReceivedQty;
                        ws.Cells[row, 5].Value = r.UpdateQty;
                        ws.Cells[row, 6].Value = r.IssueQty;
                        ws.Cells[row, 7].Value = r.HoldQty;
                        ws.Cells[row, 8].Value = r.RejectQty;
                        ws.Cells[row, 9].Value = r.ReturnQty;
                        ws.Cells[row, 10].Value = r.BalanceQty;

                        receivedTotal += r.ReceivedQty;
                        updateTotal += r.UpdateQty;
                        issueTotal += r.IssueQty;
                        holdTotal += r.HoldQty;
                        rejectTotal += r.RejectQty;
                        returnTotal += r.ReturnQty;
                        balanceTotal += r.BalanceQty;
                        row++;
                    }

                    if (rows.Count > 0)
                    {
                        ws.Cells[row, 3].Value = "Grand Total";
                        ws.Cells[row, 4].Value = receivedTotal;
                        ws.Cells[row, 5].Value = updateTotal;
                        ws.Cells[row, 6].Value = issueTotal;
                        ws.Cells[row, 7].Value = holdTotal;
                        ws.Cells[row, 8].Value = rejectTotal;
                        ws.Cells[row, 9].Value = returnTotal;
                        ws.Cells[row, 10].Value = balanceTotal;
                        using (var totalRange = ws.Cells[row, 1, row, 10])
                        {
                            totalRange.Style.Font.Bold = true;
                            totalRange.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                            totalRange.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                        }
                        row++;
                    }

                    ws.Cells[1, 1, row - 1, 10].AutoFitColumns();

                    var stream = new MemoryStream();
                    package.SaveAs(stream);
                    stream.Position = 0;
                    string fileName = $"AccessoriesItemSummary_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                    return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
                }
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // =================================================================
        // Create
        // =================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([FromForm] ItemMaster item)
        {
            try
            {
                if (ModelState.IsValid)
                {
                    bool codeExists = await _context.ItemMaster
                        .AnyAsync(i => i.ItemCode == item.ItemCode && !i.IsDeleted);
                    if (codeExists)
                        return BadRequest(new { success = false, message = "Item code already exists." });

                    item.ItemID = await _context.ItemMaster.AnyAsync()
                        ? await _context.ItemMaster.MaxAsync(i => i.ItemID) + 1
                        : 1;

                    var now = DateTime.Now;
                    var user = CurrentUser;

                    item.LastUpdated = now;
                    item.CreatedBy = user;
                    item.CreatedOn = now;
                    item.ModifiedBy = user;
                    item.IsDeleted = false;
                    item.DeletedBy = null;
                    item.DeletedOn = null;

                    _context.Add(item);
                    await _context.SaveChangesAsync();

                    return Ok(new { success = true, message = "Item created successfully" });
                }

                return BadRequest(new
                {
                    success = false,
                    message = "Validation failed",
                    errors = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage)
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // =================================================================
        // Edit – GET (load data for modal)
        // =================================================================
        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            try
            {
                var item = await _context.ItemMaster.FindAsync(id);
                if (item == null) return NotFound();

                return Json(new
                {
                    itemID = item.ItemID,
                    itemCode = item.ItemCode,
                    itemName = item.ItemName,
                    itemType = item.ItemType,
                    categoryID = item.CategoryID,
                    subCategoryID = item.SubCategoryID,
                    uOM = item.UOM,
                    secondaryUOM = item.SecondaryUOM,
                    quality = item.Quality,
                    color = item.Color,
                    description = item.Description,
                    activeStatus = item.ActiveStatus,
                    createdBy = item.CreatedBy,
                    createdOn = item.CreatedOn,
                    modifiedBy = item.ModifiedBy,
                    lastUpdated = item.LastUpdated
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // =================================================================
        // Edit – POST (save changes)
        // =================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit([FromForm] ItemMaster item)
        {
            try
            {
                if (ModelState.IsValid)
                {
                    var existing = await _context.ItemMaster.FindAsync(item.ItemID);
                    if (existing == null)
                        return NotFound(new { success = false, message = "Item not found" });

                    bool codeExists = await _context.ItemMaster
                        .AnyAsync(i => i.ItemCode == item.ItemCode && i.ItemID != item.ItemID && !i.IsDeleted);
                    if (codeExists)
                        return BadRequest(new { success = false, message = "Item code already exists." });

                    existing.ItemCode = item.ItemCode;
                    existing.ItemName = item.ItemName;
                    existing.ItemType = item.ItemType;
                    existing.CategoryID = item.CategoryID;
                    existing.SubCategoryID = item.SubCategoryID;
                    existing.UOM = item.UOM;
                    existing.SecondaryUOM = item.SecondaryUOM;
                    existing.Quality = item.Quality;
                    existing.Color = item.Color;
                    existing.Description = item.Description;
                    existing.LastUpdated = DateTime.Now;
                    existing.ModifiedBy = CurrentUser;   // <-- who edited
                    existing.ActiveStatus = item.ActiveStatus;

                    await _context.SaveChangesAsync();
                    return Ok(new { success = true, message = "Item updated successfully" });
                }

                return BadRequest(new
                {
                    success = false,
                    message = "Validation failed",
                    errors = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage)
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // =================================================================
        // Delete – POST
        // =================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            try
            {
                var item = await _context.ItemMaster.FirstOrDefaultAsync(i => i.ItemID == id && !i.IsDeleted);
                if (item == null)
                    return NotFound(new { success = false, message = "Item not found" });

                var now = DateTime.Now;
                var user = CurrentUser;

                item.IsDeleted = true;
                item.DeletedBy = user;
                item.DeletedOn = now;
                item.ModifiedBy = user;
                item.LastUpdated = now;

                _context.ItemMaster.Update(item);
                await _context.SaveChangesAsync();

                return Ok(new { success = true, message = "Item deleted successfully" });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // =================================================================
        // GetUOMCodes – autocomplete
        // =================================================================
        [HttpGet]
        public async Task<IActionResult> GetUOMCodes(string search = "", int limit = 10)
        {
            try
            {
                var query = _context.UOMMasters.Where(u => u.IsActive);

                if (!string.IsNullOrWhiteSpace(search))
                {
                    search = search.Trim();
                    query = query.Where(u =>
                        u.UOMCode.Contains(search) ||
                        u.UOMName.Contains(search));
                }

                var uomList = await query
                    .OrderBy(u => u.UOMCode)
                    .Take(limit)
                    .Select(u => new { u.UOMCode, u.UOMName })
                    .ToListAsync();

                return Json(uomList);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // =================================================================
        // GetSubCategories – cascading dropdown
        // =================================================================
        [HttpGet]
        public async Task<IActionResult> GetSubCategories(int categoryId)
        {
            try
            {
                var subCategories = await _context.SubCategoryMaster
                    .Where(s => s.CategoryID == categoryId)
                    .Select(s => new { s.SubCategoryID, s.SubCategoryName })
                    .ToListAsync();

                return Json(subCategories);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }
}