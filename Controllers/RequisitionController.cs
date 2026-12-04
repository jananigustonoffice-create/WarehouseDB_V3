using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using System.Data;
using System.Globalization;
using OfficeOpenXml;
using System.IO;
using System.Linq;
using System.Data.Common;
using System.Text.RegularExpressions;

namespace StoresManagementSystem.Controllers
{
    public class RequisitionController : Controller
    {
        private readonly StoresDbContext _context;
        private readonly IWebHostEnvironment _hostEnvironment;
        private readonly ILogger<RequisitionController> _logger;

        public RequisitionController(StoresDbContext context, IWebHostEnvironment hostEnvironment, ILogger<RequisitionController> logger)
        {
            _context = context;
            _hostEnvironment = hostEnvironment;
            _logger = logger;
        }

        public IActionResult Index()
        {
            return View();
        }

        [HttpPost]
        public async Task<IActionResult> UploadPO(Requisition model)
        {
            if (model.ExcelFile == null || model.ExcelFile.Length == 0)
            {
                return Json(new { success = false, message = "Please select a file to upload." });
            }

            // Check if file is Excel
            var fileExtension = Path.GetExtension(model.ExcelFile.FileName).ToLower();
            if (fileExtension != ".xlsx" && fileExtension != ".xls")
            {
                return Json(new { success = false, message = "Please upload an Excel file (.xlsx or .xls)." });
            }

            try
            {
                // Set EPPlus license context (for non-commercial use)
                ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

                // Dictionary to group rows by PO master key
                var poMasterGroups = new Dictionary<string, (POMaster master, List<PODetail> details)>();
                var skippedRows = new List<string>();

                // Get all existing PO numbers to check for duplicates
                var existingPOs = await _context.POMasters
                    .Select(p => p.BuyerPO)
                    .ToListAsync();

                using (var stream = new MemoryStream())
                {
                    await model.ExcelFile.CopyToAsync(stream);
                    using (var package = new ExcelPackage(stream))
                    {
                        // Process each sheet in the Excel file
                        foreach (var sheet in package.Workbook.Worksheets)
                        {
                            // Skip empty sheets
                            if (sheet.Dimension == null) continue;

                            // Find header row (assuming headers are in the first row)
                            int headerRow = 1;

                            // Create a dictionary to map column names to column indices
                            var columnMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                            for (int col = 1; col <= sheet.Dimension.End.Column; col++)
                            {
                                var headerValue = sheet.Cells[headerRow, col].Text?.Trim();
                                if (!string.IsNullOrEmpty(headerValue))
                                {
                                    // Collapse repeated spaces so "Buyer  PO" still matches "Buyer PO"
                                    headerValue = System.Text.RegularExpressions.Regex.Replace(headerValue, @"\s+", " ");
                                    columnMap[headerValue] = col;
                                }
                            }

                            // Check if required columns exist
                            if (!columnMap.ContainsKey("Buyer") ||
                                !columnMap.ContainsKey("Buyer PO") ||
                                !columnMap.ContainsKey("Style") ||
                                !columnMap.ContainsKey("Color") ||
                                !columnMap.ContainsKey("Delivery Date") ||
                                !columnMap.ContainsKey("Size") ||
                                !columnMap.ContainsKey("Order Qty"))
                            {
                                continue; // Skip this sheet if required columns are missing
                            }

                            // Process data rows
                            for (int row = headerRow + 1; row <= sheet.Dimension.End.Row; row++)
                            {
                                // Check if the row is empty
                                if (string.IsNullOrWhiteSpace(sheet.Cells[row, columnMap["Buyer"]].Text))
                                    continue;

                                // Get master data
                                var buyer = sheet.Cells[row, columnMap["Buyer"]].Text?.Trim();
                                var buyerPO = sheet.Cells[row, columnMap["Buyer PO"]].Text?.Trim();
                                var style = sheet.Cells[row, columnMap["Style"]].Text?.Trim();
                                var color = sheet.Cells[row, columnMap["Color"]].Text?.Trim();
                                var deliveryDateText = sheet.Cells[row, columnMap["Delivery Date"]].Text?.Trim();
                                var size = sheet.Cells[row, columnMap["Size"]].Text?.Trim();
                                var orderQtyText = sheet.Cells[row, columnMap["Order Qty"]].Text?.Trim();

                                // Validate required fields
                                if (string.IsNullOrWhiteSpace(buyer) ||
                                    string.IsNullOrWhiteSpace(buyerPO) ||
                                    string.IsNullOrWhiteSpace(style) ||
                                    string.IsNullOrWhiteSpace(color) ||
                                    string.IsNullOrWhiteSpace(deliveryDateText) ||
                                    string.IsNullOrWhiteSpace(size) ||
                                    string.IsNullOrWhiteSpace(orderQtyText))
                                {
                                    _logger.LogWarning($"Row {row} has missing required fields");
                                    skippedRows.Add($"{sheet.Name} row {row}: missing required field");
                                    continue;
                                }

                                // Parse delivery date (cell may hold a real date, an Excel serial or text)
                                var deliveryDate = ParseExcelDate(sheet.Cells[row, columnMap["Delivery Date"]], deliveryDateText);
                                if (deliveryDate == null)
                                {
                                    _logger.LogWarning($"Row {row} has invalid delivery date: {deliveryDateText}");
                                    skippedRows.Add($"{sheet.Name} row {row} (PO {buyerPO}): invalid delivery date '{deliveryDateText}'");
                                    continue;
                                }

                                string Opt(string header) =>
                                    columnMap.TryGetValue(header, out var c) ? sheet.Cells[row, c].Text?.Trim() : null;
                                decimal? OptDec(string header) =>
                                    decimal.TryParse(Opt(header)?.TrimEnd('%'), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : (decimal?)null;
                                DateTime? orderDate = columnMap.TryGetValue("Order Date", out var odCol)
                                    ? ParseExcelDate(sheet.Cells[row, odCol], sheet.Cells[row, odCol].Text?.Trim())
                                    : null;

                                // Parse order quantity
                                // Accept "1,200" / "100.0" style values as well as plain integers
                                int orderQty = 0;
                                if (!decimal.TryParse(orderQtyText, NumberStyles.Any, CultureInfo.InvariantCulture, out var orderQtyDec)
                                    || (orderQty = (int)Math.Round(orderQtyDec)) <= 0)
                                {
                                    _logger.LogWarning($"Row {row} has invalid order quantity: {orderQtyText}");
                                    skippedRows.Add($"{sheet.Name} row {row} (PO {buyerPO}): invalid order qty '{orderQtyText}'");
                                    continue;
                                }

                                // Create a unique key for the PO master
                                var masterKey = $"{buyer}_{buyerPO}_{style}_{color}_{deliveryDate.Value:yyyy-MM-dd}";

                                // Check if this PO master already exists in our dictionary
                                if (!poMasterGroups.ContainsKey(masterKey))
                                {
                                    // Create new PO master
                                    poMasterGroups[masterKey] = (
                                        new POMaster
                                        {
                                            Buyer = buyer,
                                            BuyerPO = buyerPO,
                                            Style = style,
                                            Color = color,
                                            DeliveryDate = deliveryDate.Value,
                                            TypeOfOrder = Opt("Type of Order"),
                                            Season = Opt("Season"),
                                            ProductType = Opt("Product Type"),
                                            SMV = OptDec("SMV"),
                                            OCSNo = Opt("OCS No"),
                                            TolerancePercent = OptDec("Tolerance %"),
                                            ShipmentMode = Opt("Shipment Mode"),
                                            Destination = Opt("Destination"),
                                            OrderDate = orderDate,
                                            CreatedDate = DateTime.Now,
                                            CreatedBy = User.Identity?.Name ?? "System"
                                        },
                                        new List<PODetail>()
                                    );
                                }

                                // Create PO detail and add to the list
                                poMasterGroups[masterKey].details.Add(new PODetail
                                {
                                    Size = size,
                                    OrderQty = orderQty
                                });
                            }
                        }
                    }
                }

                // Check if we have any data to save
                if (poMasterGroups.Count == 0)
                {
                    return Json(new { success = false, message = "No valid data found in the Excel file." });
                }

                // Separate new POs from existing ones
                var newPOs = new Dictionary<string, (POMaster master, List<PODetail> details)>();
                var skippedPOs = new List<string>();

                foreach (var group in poMasterGroups)
                {
                    var buyerPO = group.Value.master.BuyerPO;

                    // Check if this PO already exists in the database
                    if (existingPOs.Contains(buyerPO))
                    {
                        skippedPOs.Add(buyerPO);
                    }
                    else
                    {
                        newPOs.Add(group.Key, group.Value);
                    }
                }

                // Save to database
                using (var transaction = await _context.Database.BeginTransactionAsync())
                {
                    try
                    {
                        int insertedMastersCount = 0;
                        int insertedDetailsCount = 0;

                        if (newPOs.Count > 0)
                        {
                            // Save PO masters first
                            var poMasters = newPOs.Values.Select(v => v.master).ToList();
                            await _context.POMasters.AddRangeAsync(poMasters);
                            await _context.SaveChangesAsync();
                            insertedMastersCount = poMasters.Count;

                            // Now associate details with their masters and save
                            foreach (var group in newPOs.Values)
                            {
                                foreach (var detail in group.details)
                                {
                                    detail.POMasterId = group.master.Id;
                                }

                                // Update the master's details collection
                                group.master.PODetails = group.details;
                            }

                            var allDetails = newPOs.Values.SelectMany(v => v.details).ToList();
                            await _context.PODetails.AddRangeAsync(allDetails);
                            await _context.SaveChangesAsync();
                            insertedDetailsCount = allDetails.Count;
                        }

                        await transaction.CommitAsync();

                        // Create a detailed message
                        string message = $"Successfully imported {insertedMastersCount} PO masters and {insertedDetailsCount} PO details.";

                        if (skippedRows.Count > 0)
                        {
                            message += $" {skippedRows.Count} Excel rows were NOT imported: {string.Join("; ", skippedRows.Take(5))}{(skippedRows.Count > 5 ? "..." : "")}.";
                        }

                        if (skippedPOs.Count > 0)
                        {
                            message += $" Skipped {skippedPOs.Count} POs that already exist in the system.";

                            // Add the skipped PO numbers to the message (limit to 10 to avoid too long message)
                            if (skippedPOs.Count <= 10)
                            {
                                message += $" Skipped POs: {string.Join(", ", skippedPOs)}";
                            }
                            else
                            {
                                message += $" Some skipped POs: {string.Join(", ", skippedPOs.Take(10))}...";
                            }
                        }

                        return Json(new { success = true, message = message });
                    }
                    catch (DbUpdateException dbEx)
                    {
                        await transaction.RollbackAsync();

                        // Log the full exception
                        _logger.LogError(dbEx, "Database update error");

                        // Get the inner exception for more details
                        var innerException = dbEx.InnerException;
                        var errorMessage = "Error importing data: ";

                        while (innerException != null)
                        {
                            errorMessage += innerException.Message + " ";
                            innerException = innerException.InnerException;
                        }

                        return Json(new { success = false, message = errorMessage });
                    }
                    catch (Exception ex)
                    {
                        await transaction.RollbackAsync();

                        // Log the full exception
                        _logger.LogError(ex, "General error during PO import");

                        // Get the inner exception for more details
                        var innerException = ex.InnerException;
                        var errorMessage = "Error processing file: ";

                        while (innerException != null)
                        {
                            errorMessage += innerException.Message + " ";
                            innerException = innerException.InnerException;
                        }

                        return Json(new { success = false, message = errorMessage });
                    }
                }
            }
            catch (Exception ex)
            {
                // Log the full exception
                _logger.LogError(ex, "Error processing Excel file");

                // Get the inner exception for more details
                var innerException = ex.InnerException;
                var errorMessage = "Error processing file: ";

                while (innerException != null)
                {
                    errorMessage += innerException.Message + " ";
                    innerException = innerException.InnerException;
                }

                return Json(new { success = false, message = errorMessage });
            }
        }

        private static DateTime? ParseExcelDate(OfficeOpenXml.ExcelRange cell, string text)
        {
            if (cell.Value is DateTime dt) return dt;
            if (cell.Value is double serial && serial > 0) return DateTime.FromOADate(serial);
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return parsed;
            var formats = new[] { "dd-MMM-yy", "dd-MM-yyyy", "dd/MM/yyyy", "MM/dd/yyyy", "yyyy-MM-dd" };
            return DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed) ? parsed : (DateTime?)null;
        }

        // Sample file in the Plani8 Blk Plan Template layout UploadPO reads
        // (row 1 = headers, one row per size of a PO/Style/Color).
        [HttpGet]
        public IActionResult DownloadSampleExcel()
        {
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using var package = new ExcelPackage();
            var ws = package.Workbook.Worksheets.Add("PO Data");

            var headers = new[]
            {
                "Type of Order", "Buyer", "Style", "Season", "Buyer PO", "Color", "Product Type",
                "SMV", "OCS No", "Tolerance %", "Shipment Mode", "Destination",
                "Delivery Date", "Order Date", "Size", "Order Qty"
            };
            for (int i = 0; i < headers.Length; i++)
                ws.Cells[1, i + 1].Value = headers[i];

            // Two sizes of the same PO so it is clear each size is its own row
            var sizes = new[] { ("30:32", 10), ("32:32", 20) };
            for (int r = 0; r < sizes.Length; r++)
            {
                int row = r + 2;
                ws.Cells[row, 1].Value = "CONFIRMED";
                ws.Cells[row, 2].Value = "BLAKLADER";
                ws.Cells[row, 3].Value = "1699";
                ws.Cells[row, 4].Value = "B-2607-w10";
                ws.Cells[row, 5].Value = "357441";
                ws.Cells[row, 6].Value = "3399";
                ws.Cells[row, 7].Value = "TROUSERS";
                ws.Cells[row, 8].Value = 61.47;
                ws.Cells[row, 9].Value = "1831";
                ws.Cells[row, 10].Value = 0;
                ws.Cells[row, 11].Value = "Sea";
                ws.Cells[row, 12].Value = "Swden";
                ws.Cells[row, 13].Value = new DateTime(2026, 7, 15);
                ws.Cells[row, 14].Value = new DateTime(2026, 3, 5);
                ws.Cells[row, 13, row, 14].Style.Numberformat.Format = "dd-MMM-yyyy";
                ws.Cells[row, 15].Value = sizes[r].Item1;
                ws.Cells[row, 16].Value = sizes[r].Item2;
            }

            using (var range = ws.Cells[1, 1, 1, headers.Length])
            {
                range.Style.Font.Bold = true;
                range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
            }
            ws.Cells[ws.Dimension.Address].AutoFitColumns();

            return File(package.GetAsByteArray(),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                "Plani8 Blk Plan Template.xlsx");
        }

        [HttpPost]
        public async Task<IActionResult> SearchPO(string poNumber)
        {
            if (string.IsNullOrWhiteSpace(poNumber))
            {
                return Json(new { success = false, message = "Please enter a PO number to search." });
            }

            try
            {
                // Find the PO master with its details
                var poMaster = await _context.POMasters
                    .Include(p => p.PODetails)
                    .FirstOrDefaultAsync(p => p.BuyerPO == poNumber.Trim());

                if (poMaster == null)
                {
                    return Json(new { success = false, message = $"No PO found with number: {poNumber}" });
                }

                // Return the PO details as JSON
                return Json(new
                {
                    success = true,
                    data = new
                    {
                        Id = poMaster.Id,
                        Buyer = poMaster.Buyer,
                        BuyerPO = poMaster.BuyerPO,
                        Style = poMaster.Style,
                        Color = poMaster.Color,
                        DeliveryDate = poMaster.DeliveryDate.ToString("dd-MMM-yyyy"),
                        CreatedDate = poMaster.CreatedDate.ToString("dd-MMM-yyyy"),
                        CreatedBy = poMaster.CreatedBy,
                        Details = poMaster.PODetails.Select(d => new {
                            Id = d.Id,
                            Size = d.Size,
                            OrderQty = d.OrderQty
                        }).ToList()
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error searching for PO");
                return Json(new { success = false, message = "An error occurred while searching for the PO: " + (ex.InnerException?.Message ?? ex.Message) });
            }
        }

        [HttpGet]
        public async Task<IActionResult> DownloadPODetails(string poNumber)
        {
            if (string.IsNullOrWhiteSpace(poNumber))
            {
                TempData["Error"] = "PO number is required.";
                return RedirectToAction("Index");
            }

            try
            {
                // Find the PO master with its details
                var poMaster = await _context.POMasters
                    .Include(p => p.PODetails)
                    .FirstOrDefaultAsync(p => p.BuyerPO == poNumber);

                if (poMaster == null)
                {
                    TempData["Error"] = $"No PO found with number: {poNumber}";
                    return RedirectToAction("Index");
                }

                // Set EPPlus license context (for non-commercial use)
                ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

                using (var package = new ExcelPackage())
                {
                    var worksheet = package.Workbook.Worksheets.Add("PO Details");

                    // Add headers (removed PO ID)
                    worksheet.Cells[1, 1].Value = "Buyer";
                    worksheet.Cells[1, 2].Value = "Buyer PO";
                    worksheet.Cells[1, 3].Value = "Style";
                    worksheet.Cells[1, 4].Value = "Color";
                    worksheet.Cells[1, 5].Value = "Delivery Date";
                    worksheet.Cells[1, 6].Value = "Size";
                    worksheet.Cells[1, 7].Value = "Order Qty";

                    // Add data
                    int row = 2;
                    foreach (var detail in poMaster.PODetails)
                    {
                        worksheet.Cells[row, 1].Value = poMaster.Buyer;
                        worksheet.Cells[row, 2].Value = poMaster.BuyerPO;
                        worksheet.Cells[row, 3].Value = poMaster.Style;
                        worksheet.Cells[row, 4].Value = poMaster.Color;
                        worksheet.Cells[row, 5].Value = poMaster.DeliveryDate.ToString("dd-MMM-yy");
                        worksheet.Cells[row, 6].Value = detail.Size;
                        worksheet.Cells[row, 7].Value = detail.OrderQty;
                        row++;
                    }

                    // Format the header row
                    using (var range = worksheet.Cells[1, 1, 1, 7])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                    }

                    // Auto-fit columns
                    worksheet.Cells[worksheet.Dimension.Address].AutoFitColumns();

                    // Generate a unique file name
                    string fileName = $"PO_{poNumber}_{DateTime.Now:yyyyMMddHHmmss}.xlsx";

                    // Convert to byte array
                    byte[] fileBytes = package.GetAsByteArray();

                    // Return the file
                    return File(fileBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error downloading PO details");
                TempData["Error"] = "An error occurred while downloading the PO details. Please try again.";
                return RedirectToAction("Index");
            }
        }

        [HttpGet]
        public async Task<IActionResult> DownloadAllPOData()
        {
            try
            {
                // Get all PO masters with their details
                var poMasters = await _context.POMasters
                    .Include(p => p.PODetails)
                    .OrderBy(p => p.Buyer)
                    .ThenBy(p => p.BuyerPO)
                    .ToListAsync();

                if (poMasters.Count == 0)
                {
                    TempData["Error"] = "No PO data found to download.";
                    return RedirectToAction("Index");
                }

                // Set EPPlus license context (for non-commercial use)
                ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

                using (var package = new ExcelPackage())
                {
                    // Group POs by buyer
                    var buyerGroups = poMasters.GroupBy(p => p.Buyer);

                    foreach (var buyerGroup in buyerGroups)
                    {
                        // Create a clean sheet name (Excel sheet names have restrictions)
                        string sheetName = string.IsNullOrEmpty(buyerGroup.Key) ? "UnknownBuyer" : buyerGroup.Key;
                        // Remove invalid characters for Excel sheet names
                        sheetName = System.Text.RegularExpressions.Regex.Replace(sheetName, @"[\\/:*?""<>|]", "_");
                        // Limit sheet name to 31 characters (Excel limit)
                        if (sheetName.Length > 31)
                            sheetName = sheetName.Substring(0, 31);

                        var worksheet = package.Workbook.Worksheets.Add(sheetName);

                        // Add headers (removed PO ID)
                        worksheet.Cells[1, 1].Value = "Buyer";
                        worksheet.Cells[1, 2].Value = "Buyer PO";
                        worksheet.Cells[1, 3].Value = "Style";
                        worksheet.Cells[1, 4].Value = "Color";
                        worksheet.Cells[1, 5].Value = "Delivery Date";
                        worksheet.Cells[1, 6].Value = "Size";
                        worksheet.Cells[1, 7].Value = "Order Qty";

                        // Add data for this buyer
                        int row = 2;
                        foreach (var poMaster in buyerGroup)
                        {
                            foreach (var detail in poMaster.PODetails)
                            {
                                worksheet.Cells[row, 1].Value = poMaster.Buyer;
                                worksheet.Cells[row, 2].Value = poMaster.BuyerPO;
                                worksheet.Cells[row, 3].Value = poMaster.Style;
                                worksheet.Cells[row, 4].Value = poMaster.Color;
                                worksheet.Cells[row, 5].Value = poMaster.DeliveryDate.ToString("dd-MMM-yy");
                                worksheet.Cells[row, 6].Value = detail.Size;
                                worksheet.Cells[row, 7].Value = detail.OrderQty;
                                row++;
                            }
                        }

                        // Format the header row
                        using (var range = worksheet.Cells[1, 1, 1, 7])
                        {
                            range.Style.Font.Bold = true;
                            range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                            range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                        }

                        // Auto-fit columns
                        worksheet.Cells[worksheet.Dimension.Address].AutoFitColumns();

                        // Add a title row at the top
                        worksheet.InsertRow(1, 1);
                        worksheet.Cells[1, 1, 1, 7].Merge = true;
                        worksheet.Cells[1, 1].Value = $"PO Data for {buyerGroup.Key}";
                        worksheet.Cells[1, 1].Style.Font.Bold = true;
                        worksheet.Cells[1, 1].Style.Font.Size = 14;
                        worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;
                    }

                    // Generate a unique file name
                    string fileName = $"All_PO_Data_{DateTime.Now:yyyyMMddHHmmss}.xlsx";

                    // Convert to byte array
                    byte[] fileBytes = package.GetAsByteArray();

                    // Return the file
                    return File(fileBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error downloading all PO data");
                TempData["Error"] = "An error occurred while downloading the PO data. Please try again.";
                return RedirectToAction("Index");
            }
        }

        #region Consumption Methods

        // ====================================================================
        // FIXED: GetBuyerPOs - Removed 14-day date filter
        // ====================================================================
        [HttpGet]
        public async Task<IActionResult> GetBuyerPOs()
        {
            try
            {
                // FIXED: Get ALL BuyerPOs without date filter
                // Previous code had: .Where(p => p.DeliveryDate >= fourteenDaysAgo)
                // This caused POs with older delivery dates to not appear in dropdown
                var buyerPOs = await _context.POMasters
                    .Select(p => p.BuyerPO)
                    .Distinct()
                    .OrderBy(p => p)
                    .ToListAsync();

                return Json(new { success = true, data = buyerPOs });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching Buyer POs");
                return Json(new { success = false, message = "Error fetching Buyer POs: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetStyleByBuyerPO(string buyerPO)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(buyerPO))
                {
                    return Json(new { success = false, message = "Buyer PO is required" });
                }

                var style = await _context.POMasters
                    .Where(p => p.BuyerPO == buyerPO)
                    .Select(p => p.Style)
                    .FirstOrDefaultAsync();

                if (string.IsNullOrEmpty(style))
                {
                    return Json(new { success = false, message = $"No Style found for Buyer PO: {buyerPO}" });
                }

                return Json(new { success = true, data = style });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching Style for Buyer PO: {BuyerPO}", buyerPO);
                return Json(new { success = false, message = "Error fetching Style: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetColorsByBuyerPOAndStyle(string buyerPO, string style)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(buyerPO) || string.IsNullOrWhiteSpace(style))
                {
                    return Json(new { success = false, message = "Buyer PO and Style are required" });
                }

                var colors = await _context.POMasters
                    .Where(p => p.BuyerPO == buyerPO && p.Style == style)
                    .Select(p => p.Color)
                    .Distinct()
                    .OrderBy(c => c)
                    .ToListAsync();

                return Json(new { success = true, data = colors });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching Colors for Buyer PO: {BuyerPO} and Style: {Style}", buyerPO, style);
                return Json(new { success = false, message = "Error fetching Colors: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetItemCodesByStyle(string style)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(style))
                {
                    return Json(new { success = false, message = "Style is required" });
                }

                // Try to get item codes directly, and handle the exception if the table doesn't exist
                try
                {
                    var rawItemCodes = await _context.StyleMasters
                        .Where(s => s.Model == style)
                        .Select(s => s.ItemCode)
                        .ToListAsync();

                    // Split comma-separated item codes and flatten the list
                    var itemCodes = new List<string>();
                    foreach (var code in rawItemCodes)
                    {
                        if (!string.IsNullOrEmpty(code))
                        {
                            // Split by comma and trim each part
                            var splitCodes = code.Split(',')
                                .Select(c => c.Trim())
                                .Where(c => !string.IsNullOrEmpty(c));

                            itemCodes.AddRange(splitCodes);
                        }
                    }

                    // Remove duplicates and order
                    itemCodes = itemCodes.Distinct().OrderBy(c => c).ToList();

                    return Json(new { success = true, data = itemCodes });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "StyleMasters table may not exist or query failed for Style: {Style}", style);
                    return Json(new
                    {
                        success = false,
                        message = "StyleMasters table is not available. Please contact administrator to set up the StyleMaster table."
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching ItemCodes for Style: {Style}", style);
                return Json(new { success = false, message = $"Error fetching ItemCodes: {ex.Message}" });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetItemDetailsByItemCode(string itemCode)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(itemCode))
                {
                    return Json(new { success = false, message = "ItemCode is required" });
                }

                // Try to get item details directly, and handle the exception if the table doesn't exist
                try
                {
                    var itemDetails = await _context.ItemMaster
                        .Where(i => i.ItemCode == itemCode)
                        .Select(i => new { i.ItemName, i.UOM })
                        .FirstOrDefaultAsync();

                    if (itemDetails == null)
                    {
                        _logger.LogWarning("No Item found for ItemCode: {ItemCode}", itemCode);
                        return Json(new { success = false, message = $"No Item found with code: {itemCode}" });
                    }

                    return Json(new
                    {
                        success = true,
                        itemName = itemDetails.ItemName,
                        uom = itemDetails.UOM
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "ItemMaster table may not exist or query failed for ItemCode: {ItemCode}", itemCode);
                    return Json(new
                    {
                        success = false,
                        message = "ItemMaster table is not available. Please contact administrator."
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching ItemDetails for ItemCode: {ItemCode}", itemCode);
                return Json(new { success = false, message = $"Error fetching ItemDetails: {ex.Message}" });
            }
        }

        // ====================================================================
        // Tech Pack No dropdown (replaces the old free-text Version field) and
        // the auto-loaded BOM item grid, both driven by dbo.GarmentBomItems.
        // ====================================================================
        [HttpGet]
        public async Task<IActionResult> GetTechPackNosByStyle(string style)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(style))
                    return Json(new { success = false, message = "Style is required" });

                var techPackNos = new List<string>();
                var conn = _context.Database.GetDbConnection();
                await conn.OpenAsync();
                try
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
SELECT DISTINCT TechPackNo FROM dbo.GarmentBomItems
WHERE Style = @Style AND TechPackNo IS NOT NULL AND TechPackNo <> ''
ORDER BY TechPackNo;";
                    AddParam(cmd, "@Style", style);
                    using var rd = await cmd.ExecuteReaderAsync();
                    while (await rd.ReadAsync()) techPackNos.Add(rd.GetString(0));
                }
                finally
                {
                    await conn.CloseAsync();
                }

                return Json(new { success = true, data = techPackNos });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching Tech Pack Nos for Style: {Style}", style);
                return Json(new { success = false, message = "Error fetching Tech Pack Nos: " + ex.Message });
            }
        }

        // Auto-loads the consumption grid rows from GarmentBomItems for the
        // selected Style + Tech Pack No. ItemCode is derived (not stored) as
        // ItemNo + the digits-only part of ColorCode, e.g. ItemNo "R1234" +
        // ColorCode "8908 Black" => ItemCode "R12348908". Color is NOT used
        // to filter GarmentBomItems - the PO screen's Color field and the
        // tech pack BOM's Colorway/ColorCode use unrelated naming, so BOM
        // rows for every colourway under this Style+TechPackNo are returned.
        // ConsumptionQty is the raw per-unit BOM quantity; the client
        // multiplies it by the Buyer PO Qty (see GetBuyerPOOrderQty below)
        // to get PO Consumption.
        [HttpGet]
        public async Task<IActionResult> GetGarmentBomConsumptionItems(string style, string techPackNo)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(style) || string.IsNullOrWhiteSpace(techPackNo))
                {
                    return Json(new { success = false, message = "Style and Tech Pack No are required" });
                }

                var rawRows = new List<(string ItemCode, string Description, string ColourCode, decimal ConsumptionQty, string UOM)>();
                var conn = _context.Database.GetDbConnection();
                await conn.OpenAsync();
                try
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
SELECT ItemNo, ColorCode, Description, Qty, UOM FROM dbo.GarmentBomItems
WHERE Style = @Style AND TechPackNo = @TechPackNo
ORDER BY RowNo;";
                    AddParam(cmd, "@Style", style);
                    AddParam(cmd, "@TechPackNo", techPackNo);

                    using var rd = await cmd.ExecuteReaderAsync();
                    while (await rd.ReadAsync())
                    {
                        var itemNo = rd.IsDBNull(0) ? "" : rd.GetString(0);
                        var colorCode = rd.IsDBNull(1) ? "" : rd.GetString(1);
                        var colorDigits = Regex.Replace(colorCode, @"[^0-9]", "");

                        rawRows.Add((
                            itemNo + colorDigits,
                            rd.IsDBNull(2) ? null : rd.GetString(2),
                            colorCode,
                            rd.IsDBNull(3) ? 0 : rd.GetDecimal(3),
                            rd.IsDBNull(4) ? null : rd.GetString(4)
                        ));
                    }
                }
                finally
                {
                    await conn.CloseAsync();
                }

                // PO Consumption (and the 90% exceed check) only applies to items whose
                // ItemMaster.ItemType is "Fabric" - other item types don't carry a PO
                // Consumption value, so flag which rows are Fabric for the client.
                var itemCodes = rawRows.Select(r => r.ItemCode).Distinct().ToList();
                var fabricItemCodes = new HashSet<string>(
                    await _context.ItemMaster
                        .Where(i => itemCodes.Contains(i.ItemCode) && i.ItemType == "Fabric")
                        .Select(i => i.ItemCode)
                        .ToListAsync());

                var list = rawRows.Select(r => new
                {
                    ItemCode = r.ItemCode,
                    Description = r.Description,
                    ColourCode = r.ColourCode,
                    ConsumptionQty = r.ConsumptionQty,
                    UOM = r.UOM,
                    IsFabric = fabricItemCodes.Contains(r.ItemCode)
                }).ToList();

                return Json(new { success = true, data = list });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching GarmentBomItems for consumption: Style={Style}, TechPackNo={TechPackNo}", style, techPackNo);
                return Json(new { success = false, message = "Error fetching BOM items: " + ex.Message });
            }
        }

        // Auto-fills the PO Qty field: total Order Qty (summed across sizes)
        // for the exact Buyer PO + Style + Color the user has selected.
        [HttpGet]
        public async Task<IActionResult> GetBuyerPOOrderQty(string buyerPO, string style, string color)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(buyerPO) || string.IsNullOrWhiteSpace(style) || string.IsNullOrWhiteSpace(color))
                {
                    return Json(new { success = false, message = "Buyer PO, Style and Color are required" });
                }

                var poMaster = await _context.POMasters
                    .Include(p => p.PODetails)
                    .FirstOrDefaultAsync(p => p.BuyerPO == buyerPO && p.Style == style && p.Color == color);

                var totalOrderQty = poMaster?.PODetails.Sum(d => d.OrderQty) ?? 0;

                return Json(new { success = true, data = totalOrderQty });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching Order Qty: BuyerPO={BuyerPO}, Style={Style}, Color={Color}", buyerPO, style, color);
                return Json(new { success = false, message = "Error fetching Order Qty: " + ex.Message });
            }
        }

        private static void AddParam(IDbCommand cmd, string name, object value)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }

        [HttpGet]
        public async Task<IActionResult> CheckExistingConsumption(string buyerPO, string style, string color, string version)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(buyerPO) || string.IsNullOrWhiteSpace(style) ||
                    string.IsNullOrWhiteSpace(color) || string.IsNullOrWhiteSpace(version))
                {
                    return Json(new { success = false, message = "All fields are required to check existing consumption" });
                }

                // Check if a consumption master record already exists
                var existingMaster = await _context.ConsumptionMasters
                    .Include(cm => cm.ConsumptionDetails)
                    .FirstOrDefaultAsync(cm => cm.BuyerPO == buyerPO &&
                                              cm.Model == style &&
                                              cm.Colour == color &&
                                              cm.Version == version);

                if (existingMaster == null)
                {
                    return Json(new { success = true, exists = false });
                }

                // If exists, return the details
                var details = existingMaster.ConsumptionDetails.Select(cd => new {
                    ConDetailId = cd.ConDetailId,
                    ItemCode = cd.ItemCode,
                    MakerConsumption = cd.MakerConsumption
                }).ToList();

                // Get item names and UOM for each item code
                var itemDetails = new List<object>();
                foreach (var detail in details)
                {
                    var item = await _context.ItemMaster
                        .Where(i => i.ItemCode == detail.ItemCode)
                        .Select(i => new { i.ItemName, i.UOM })
                        .FirstOrDefaultAsync();

                    itemDetails.Add(new
                    {
                        ConDetailId = detail.ConDetailId,
                        ItemCode = detail.ItemCode,
                        ItemName = item?.ItemName ?? "",
                        UOM = item?.UOM ?? "",
                        MakerConsumption = detail.MakerConsumption
                    });
                }

                return Json(new
                {
                    success = true,
                    exists = true,
                    data = new
                    {
                        ConId = existingMaster.ConId,
                        Date = existingMaster.Date.ToString("yyyy-MM-dd"),
                        Details = itemDetails
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking existing consumption");
                return Json(new { success = false, message = "Error checking existing consumption data" });
            }
        }

        // Get consumption records by style
        [HttpGet]
        public async Task<IActionResult> GetConsumptionByStyle(string style)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(style))
                {
                    return Json(new { success = false, message = "Style is required" });
                }

                var records = await _context.ConsumptionMasters
                    .Where(cm => cm.Model == style)
                    .Include(cm => cm.ConsumptionDetails)
                    .OrderByDescending(cm => cm.CreatedDate)
                    .ToListAsync();

                var result = records.Select(r => new
                {
                    r.ConId,
                    r.BuyerPO,
                    r.Model,
                    r.Colour,
                    r.Version,
                    r.Date,
                    DetailsCount = r.ConsumptionDetails.Count
                }).ToList();

                return Json(new { success = true, data = result });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching consumption records for style: {Style}", style);
                return Json(new { success = false, message = "Error fetching consumption records" });
            }
        }

        // Get consumption record by ID
        [HttpGet]
        public async Task<IActionResult> GetConsumptionById(int conId)
        {
            try
            {
                var record = await _context.ConsumptionMasters
                    .Include(cm => cm.ConsumptionDetails)
                    .FirstOrDefaultAsync(cm => cm.ConId == conId);

                if (record == null)
                {
                    return Json(new { success = false, message = "Consumption record not found" });
                }

                // Get item details for each consumption detail
                var details = new List<object>();
                foreach (var detail in record.ConsumptionDetails)
                {
                    var item = await _context.ItemMaster
                        .Where(i => i.ItemCode == detail.ItemCode)
                        .Select(i => new { i.ItemName, i.UOM })
                        .FirstOrDefaultAsync();

                    details.Add(new
                    {
                        ConDetailId = detail.ConDetailId,
                        ItemCode = detail.ItemCode,
                        ItemName = item?.ItemName ?? "",
                        UOM = item?.UOM ?? "",
                        MakerConsumption = detail.MakerConsumption
                    });
                }

                return Json(new
                {
                    success = true,
                    data = new
                    {
                        record.ConId,
                        record.BuyerPO,
                        record.Model,
                        record.Colour,
                        record.Version,
                        Date = record.Date.ToString("yyyy-MM-dd"),
                        Details = details
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching consumption record: {ConId}", conId);
                return Json(new { success = false, message = "Error fetching consumption record" });
            }
        }

        [HttpPost]
        public async Task<IActionResult> SaveConsumption([FromBody] ConsumptionSaveRequest request)
        {
            try
            {
                // Temporary header-only save: master row with no accessory rows,
                // to be completed later through the normal update path (ConId).
                if (request.WithoutAccessories)
                {
                    if (string.IsNullOrWhiteSpace(request.BuyerPO) ||
                        string.IsNullOrWhiteSpace(request.Style) ||
                        string.IsNullOrWhiteSpace(request.Color) ||
                        string.IsNullOrWhiteSpace(request.Version))
                    {
                        return Json(new { success = false, message = "Buyer PO, Style, Color and Tech Pack No are required" });
                    }
                    // Fabric rows with a Maker Consumption are kept; accessories are not sent.
                    request.Consumptions = (request.Consumptions ?? new List<Consumption>())
                        .Where(c => !string.IsNullOrWhiteSpace(c.ItemCode) && !string.IsNullOrWhiteSpace(c.MakerConsumption))
                        .ToList();
                }

                if (!request.WithoutAccessories && (request.Consumptions == null || request.Consumptions.Count == 0))
                {
                    return Json(new { success = false, message = "No consumption data provided" });
                }

                // Validate each consumption record
                foreach (var consumption in request.Consumptions)
                {
                    // Only ItemCode + MakerConsumption are stored on a detail row, so the
                    // temporary save does not insist on the display-only name / UOM.
                    if (string.IsNullOrWhiteSpace(consumption.BuyerPO) ||
                        string.IsNullOrWhiteSpace(consumption.Style) ||
                        string.IsNullOrWhiteSpace(consumption.Color) ||
                        string.IsNullOrWhiteSpace(consumption.Version) ||
                        string.IsNullOrWhiteSpace(consumption.ItemCode) ||
                        (!request.WithoutAccessories &&
                            (string.IsNullOrWhiteSpace(consumption.ItemName) || string.IsNullOrWhiteSpace(consumption.UOM))) ||
                        string.IsNullOrWhiteSpace(consumption.MakerConsumption))
                    {
                        return Json(new { success = false, message = "All fields are required for each item" });
                    }
                }

                // Check if this is an update (ConId provided) or a new record
                bool isUpdate = request.ConId > 0;

                using (var transaction = await _context.Database.BeginTransactionAsync())
                {
                    try
                    {
                        ConsumptionMaster consumptionMaster;

                        if (isUpdate)
                        {
                            // This is an update to an existing record
                            consumptionMaster = await _context.ConsumptionMasters
                                .Include(cm => cm.ConsumptionDetails)
                                .FirstOrDefaultAsync(cm => cm.ConId == request.ConId);

                            if (consumptionMaster == null)
                            {
                                return Json(new { success = false, message = "Consumption record not found" });
                            }

                            // Update master fields
                            consumptionMaster.Date = request.WithoutAccessories ? request.Date : request.Consumptions.First().Date;
                            consumptionMaster.ModifiedBy = User.Identity?.Name ?? "System";
                            consumptionMaster.ModifiedDate = DateTime.Now;

                            // Delete existing details
                            _context.ConsumptionDetails.RemoveRange(consumptionMaster.ConsumptionDetails);
                            await _context.SaveChangesAsync();
                        }
                        else
                        {
                            // Create new master record
                            var firstItem = request.WithoutAccessories
                                ? new Consumption { BuyerPO = request.BuyerPO, Style = request.Style, Color = request.Color, Version = request.Version, Date = request.Date }
                                : request.Consumptions.First();
                            var currentUser = User.Identity?.Name ?? "System";
                            var now = DateTime.Now;

                            consumptionMaster = new ConsumptionMaster
                            {
                                BuyerPO = firstItem.BuyerPO,
                                Model = firstItem.Style,
                                Colour = firstItem.Color,
                                Version = firstItem.Version,
                                Date = firstItem.Date,
                                CreatedBy = currentUser,
                                CreatedDate = now,
                                ModifiedBy = currentUser,
                                ModifiedDate = now
                            };

                            // Add the master record
                            await _context.ConsumptionMasters.AddAsync(consumptionMaster);
                            await _context.SaveChangesAsync();
                        }

                        // Create detail records for each item
                        var consumptionDetails = new List<ConsumptionDetail>();
                        foreach (var item in request.Consumptions)
                        {
                            consumptionDetails.Add(new ConsumptionDetail
                            {
                                ConId = consumptionMaster.ConId,
                                ItemCode = item.ItemCode,
                                MakerConsumption = item.MakerConsumption
                            });
                        }

                        // Add all detail records
                        await _context.ConsumptionDetails.AddRangeAsync(consumptionDetails);
                        await _context.SaveChangesAsync();

                        // Commit the transaction
                        await transaction.CommitAsync();

                        _logger.LogInformation($"Successfully saved {request.Consumptions.Count} consumption records with ConId: {consumptionMaster.ConId}");

                        return Json(new
                        {
                            success = true,
                            message = request.WithoutAccessories ?
                                "Consumption saved without accessories (temporary) - add accessories later by selecting the same PO/Style/Color/Tech Pack" :
                                isUpdate ?
                                $"Successfully updated {request.Consumptions.Count} consumption records" :
                                $"Successfully saved {request.Consumptions.Count} consumption records",
                            conId = consumptionMaster.ConId
                        });
                    }
                    catch (DbUpdateException dbEx)
                    {
                        await transaction.RollbackAsync();
                        _logger.LogError(dbEx, "Database update error while saving consumption data");

                        // Get the inner exception for more details
                        var innerException = dbEx.InnerException;
                        var errorMessage = "Error saving consumption data: ";

                        while (innerException != null)
                        {
                            errorMessage += innerException.Message + " ";
                            innerException = innerException.InnerException;
                        }

                        return Json(new { success = false, message = errorMessage });
                    }
                    catch (Exception ex)
                    {
                        await transaction.RollbackAsync();
                        _logger.LogError(ex, "Error saving consumption data");

                        // Get the inner exception for more details
                        var innerException = ex.InnerException;
                        var errorMessage = "Error saving consumption data: ";

                        while (innerException != null)
                        {
                            errorMessage += innerException.Message + " ";
                            innerException = innerException.InnerException;
                        }

                        return Json(new { success = false, message = errorMessage });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing consumption data");
                return Json(new { success = false, message = "Error processing consumption data" });
            }
        }

        [HttpGet]
        public async Task<IActionResult> CheckDatabaseSetup()
        {
            try
            {
                var result = new
                {
                    POMastersExists = await TableExistsAsync("POMasters"),
                    PODetailsExists = await TableExistsAsync("PODetails"),
                    StyleMastersExists = await TableExistsAsync("StyleMasters"),
                    ItemMasterExists = await TableExistsAsync("ItemMaster"),
                    ConsumptionMastersExists = await TableExistsAsync("ConsumptionMasters"),
                    ConsumptionDetailsExists = await TableExistsAsync("ConsumptionDetails")
                };

                return Json(new { success = true, data = result });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking database setup");
                return Json(new { success = false, message = $"Error checking database: {ex.Message}" });
            }
        }

        [HttpGet]
        public async Task<IActionResult> InitializeStyleMasterTable()
        {
            try
            {
                // Check if table already exists
                if (await TableExistsAsync("StyleMasters"))
                {
                    return Json(new { success = false, message = "StyleMasters table already exists" });
                }

                // Create the table using raw SQL
                await _context.Database.ExecuteSqlRawAsync(@"
                    CREATE TABLE StyleMasters (
                        Id INT IDENTITY(1,1) PRIMARY KEY,
                        Model NVARCHAR(50) NOT NULL,
                        ItemCode NVARCHAR(50) NOT NULL
                    )");

                return Json(new { success = true, message = "StyleMasters table created successfully with sample data" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error initializing StyleMasters table");
                return Json(new { success = false, message = $"Error initializing table: {ex.Message}" });
            }
        }

        [HttpGet]
        public async Task<IActionResult> InitializeConsumptionTables()
        {
            try
            {
                // Check if tables already exist
                bool masterExists = await TableExistsAsync("ConsumptionMasters");
                bool detailExists = await TableExistsAsync("ConsumptionDetails");

                if (masterExists && detailExists)
                {
                    return Json(new { success = false, message = "Consumption tables already exist" });
                }

                // Create the tables using raw SQL
                if (!masterExists)
                {
                    await _context.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE ConsumptionMasters (
                    ConId INT IDENTITY(1,1) PRIMARY KEY,
                    BuyerPO NVARCHAR(50) NOT NULL,
                    Model NVARCHAR(50) NOT NULL,
                    Colour NVARCHAR(50) NOT NULL,
                    Version NVARCHAR(50) NOT NULL,
                    Date DATE NOT NULL,
                    CreatedBy NVARCHAR(100) NOT NULL,
                    CreatedDate DATETIME2 NOT NULL DEFAULT GETDATE(),
                    ModifiedBy NVARCHAR(100) NOT NULL,
                    ModifiedDate DATETIME2 NOT NULL DEFAULT GETDATE()
                )");
                }

                if (!detailExists)
                {
                    await _context.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE ConsumptionDetails (
                    ConDetailId INT IDENTITY(1,1) PRIMARY KEY,
                    ConId INT NOT NULL,
                    ItemCode NVARCHAR(50) NOT NULL,
                    MakerConsumption NVARCHAR(100) NOT NULL,
                    CONSTRAINT FK_ConsumptionDetails_ConsumptionMasters FOREIGN KEY (ConId) REFERENCES ConsumptionMasters(ConId)
                )");
                }

                return Json(new { success = true, message = "Consumption tables created successfully" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error initializing Consumption tables");
                return Json(new { success = false, message = $"Error initializing tables: {ex.Message}" });
            }
        }

        #endregion

        #region Helper Methods

        private async Task<bool> TableExistsAsync(string tableName)
        {
            try
            {
                // Use a direct database connection approach to avoid SqlQueryRaw issues
                var connection = _context.Database.GetDbConnection();
                await connection.OpenAsync();

                using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = @tableName";
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@tableName";
                parameter.Value = tableName;
                command.Parameters.Add(parameter);

                var result = await command.ExecuteScalarAsync();
                await connection.CloseAsync();

                return Convert.ToInt32(result) > 0;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking if table {TableName} exists", tableName);
                return false;
            }
        }

        #endregion
    }

    // Add this model for the consumption save request
    public class ConsumptionSaveRequest
    {
        public int ConId { get; set; }
        public List<Consumption> Consumptions { get; set; }

        // Header-only save (no accessories yet): the master fields travel here
        // because there are no Consumptions rows to read them from.
        public bool WithoutAccessories { get; set; }
        public string BuyerPO { get; set; }
        public string Style { get; set; }
        public string Color { get; set; }
        public string Version { get; set; }
        public DateTime Date { get; set; }
    }
}

