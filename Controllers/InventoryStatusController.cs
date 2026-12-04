using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using StoresManagementSystem.Models;
using Microsoft.Extensions.Configuration;
using OfficeOpenXml;
using System.IO;

namespace StoresManagementSystem.Controllers
{
    public class InventoryStatusController : Controller
    {
        private readonly IConfiguration _configuration;

        public InventoryStatusController(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        private string GetConnectionString()
        {
            return _configuration.GetConnectionString("DefaultConnection");
        }

      

        public IActionResult Index()
        {
            return View(new InventoryStatusViewModel());
        }

        /// <summary>
        /// Auto-suggest API for ItemCode search
        /// UPDATED: Now includes Description
        /// </summary>
        [HttpGet]
        public JsonResult GetItemCodes(string term)
        {
            var suggestions = new List<ItemCodeSuggestion>();

            if (string.IsNullOrWhiteSpace(term))
            {
                return Json(suggestions);
            }

            try
            {
                using (var connection = new SqlConnection(GetConnectionString()))
                {
                    connection.Open();

                    string query = @"
                        SELECT TOP 15 
                            ItemCode, 
                            ItemName, 
                            Quality,
                            Description
                        FROM ItemMaster 
                        WHERE ItemCode LIKE @term + '%' 
                          AND ActiveStatus = 1 
                        ORDER BY ItemCode";

                    using (var command = new SqlCommand(query, connection))
                    {
                        command.Parameters.AddWithValue("@term", term);

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                suggestions.Add(new ItemCodeSuggestion
                                {
                                    ItemCode = reader["ItemCode"].ToString(),
                                    ItemName = reader["ItemName"]?.ToString() ?? "",
                                    Quality = reader["Quality"]?.ToString() ?? "",
                                    Description = reader["Description"]?.ToString() ?? "" 
                                });
                            }
                        }
                    }
                }
            }
            catch (System.Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}");
            }

            return Json(suggestions);
        }

        /// <summary>
        /// Get inventory status details for selected ItemCode
        /// UPDATED: Now includes RollNumber, Supplier (from Supplier table), and Status
        /// </summary>
        [HttpGet]
        public JsonResult GetInventoryStatus(string itemCode)
        {
            return Json(FetchInventoryStatus(itemCode));
        }

        private List<InventoryStatusDetail> FetchInventoryStatus(string itemCode)
        {
            var details = new List<InventoryStatusDetail>();
            bool hasItemCode = !string.IsNullOrWhiteSpace(itemCode);

            try
            {
                using (var connection = new SqlConnection(GetConnectionString()))
                {
                    connection.Open();

                    // UPDATED QUERY: Added RollNumber, Supplier (join with Supplier table), and Status.
                    // ItemCode/ItemName included so the no-filter (load all) case can tell rows apart.
                    // WHERE clause only applied when an item code was given - otherwise every item loads.
                    string query = @"
                        SELECT
                            IM.ItemCode,
                            IM.ItemName,
                            ISNULL(IM.Description, '-') AS Description,
                            L.FactoryCode,
                            L.RackName,
                            L.ShellName,
                            L.BinName,
                            IID.PONumber,
                            INV.InvoiceNumber,
                            IID.QtyMTS,
                            ISNULL(IID.IssueQty, '0') AS IssueQty,
                            ISNULL(IID.ReturnQty, '0') AS ReturnQty,
                            ISNULL(IID.SequenceNumber, '') AS SequenceNumber,
                            IID.RollNumber,
                            ISNULL(S.SName, '-') AS Supplier,
                            ISNULL(IID.Status, '-') AS Status
                        FROM InvoiceItemDetails IID
                        INNER JOIN ItemMaster IM ON IID.ItemID = IM.ItemID
                        INNER JOIN InvoiceDetails INV ON IID.InvoiceID = INV.InvoiceID
                        LEFT JOIN Location L ON IID.LocationRefNo = CAST(L.SequenceNumber AS VARCHAR)
                        LEFT JOIN Supplier S ON INV.SCode = S.SCode"
                        + (hasItemCode ? " WHERE IM.ItemCode = @ItemCode" : "") + @"
                        ORDER BY IM.ItemCode, L.FactoryCode, L.RackName, L.ShellName, L.BinName, INV.InvoiceNumber";

                    using (var command = new SqlCommand(query, connection))
                    {
                        if (hasItemCode)
                        {
                            command.Parameters.AddWithValue("@ItemCode", itemCode);
                        }

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                // One malformed row (e.g. a non-numeric QtyMTS) must not abort every
                                // row after it - Convert.ToDecimal throwing here used to bubble up to
                                // the outer catch, which silently returned only the rows read so far.
                                try
                                {
                                    details.Add(new InventoryStatusDetail
                                    {
                                        ItemCode = reader["ItemCode"]?.ToString() ?? "-",
                                        ItemName = reader["ItemName"]?.ToString() ?? "-",
                                        Description = reader["Description"]?.ToString() ?? "-",
                                        FactoryCode = reader["FactoryCode"]?.ToString() ?? "-",

                                        RackName = reader["RackName"]?.ToString() ?? "-",
                                        ShellName = reader["ShellName"]?.ToString() ?? "-",
                                        BinName = reader["BinName"]?.ToString() ?? "-",
                                        PONumber = reader["PONumber"]?.ToString() ?? "-",
                                        InvoiceNumber = reader["InvoiceNumber"]?.ToString() ?? "-",
                                        QtyMTS = ParseDecimal(reader["QtyMTS"]),
                                        IssueQty = ParseDecimal(reader["IssueQty"]),
                                        ReturnQty = ParseDecimal(reader["ReturnQty"]),
                                        SequenceNumber = reader["SequenceNumber"]?.ToString() ?? "",
                                        RollNumber = reader["RollNumber"]?.ToString() ?? "-",
                                        Supplier = reader["Supplier"]?.ToString() ?? "-",
                                        Status = reader["Status"]?.ToString() ?? "-"
                                    });
                                }
                                catch (System.Exception rowEx)
                                {
                                    System.Diagnostics.Debug.WriteLine($"Row skipped: {rowEx.Message}");
                                }
                            }
                        }
                    }
                }
            }
            catch (System.Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}");
            }

            return details;
        }

        private static decimal ParseDecimal(object value)
        {
            if (value == null || value == DBNull.Value) return 0;
            return decimal.TryParse(value.ToString(), out var d) ? d : 0;
        }

        // ==================================================
        // GET: export this item code's inventory status to a real Excel file
        // ==================================================
        [HttpGet]
        public IActionResult ExportToExcel(string itemCode, string factoryCode = null)
        {
            // Detail export mirrors the on-screen detail view - split-off rolls are
            // real stock and shown; a parent closed by a split (QtyMTS 0, its qty
            // now on the split rolls) is left out.
            // factoryCode is supplied by the Factory-wise tab to scope the export.
            var details = FetchInventoryStatus(itemCode)
                .Where(d => !d.IsClosedBySplit)
                .Where(d => string.IsNullOrWhiteSpace(factoryCode) || d.FactoryCode == factoryCode)
                .ToList();

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("Inventory Status");

                string titleItem = string.IsNullOrWhiteSpace(itemCode) ? "All Items" : itemCode;
                worksheet.Cells[1, 1].Value = $"Inventory Status - {titleItem} - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 12].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "Item Code";
                worksheet.Cells[2, 2].Value = "Item Name";
                worksheet.Cells[2, 3].Value = "Factory";
                worksheet.Cells[2, 4].Value = "Rack";
                worksheet.Cells[2, 5].Value = "Shell";
                worksheet.Cells[2, 6].Value = "Bin";
                worksheet.Cells[2, 7].Value = "Roll Number";
                worksheet.Cells[2, 8].Value = "PO Number";
                worksheet.Cells[2, 9].Value = "Invoice Number";
                worksheet.Cells[2, 10].Value = "Supplier";
                worksheet.Cells[2, 11].Value = "Status";
                worksheet.Cells[2, 12].Value = "Qty (MTS)";

                using (var range = worksheet.Cells[2, 1, 2, 12])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 3;
                decimal totalQty = 0;
                foreach (var d in details)
                {
                    worksheet.Cells[row, 1].Value = d.ItemCode;
                    worksheet.Cells[row, 2].Value = d.ItemName;
                    worksheet.Cells[row, 3].Value = d.FactoryCode;
                    worksheet.Cells[row, 4].Value = d.RackName;
                    worksheet.Cells[row, 5].Value = d.ShellName;
                    worksheet.Cells[row, 6].Value = d.BinName;
                    worksheet.Cells[row, 7].Value = d.RollNumber;
                    worksheet.Cells[row, 8].Value = d.PONumber;
                    worksheet.Cells[row, 9].Value = d.InvoiceNumber;
                    worksheet.Cells[row, 10].Value = d.Supplier;
                    worksheet.Cells[row, 11].Value = d.Status;
                    worksheet.Cells[row, 12].Value = d.QtyMTS;
                    totalQty += d.QtyMTS;
                    row++;
                }

                worksheet.Cells[row, 11].Value = "Total";
                worksheet.Cells[row, 11].Style.Font.Bold = true;
                worksheet.Cells[row, 12].Value = totalQty;
                worksheet.Cells[row, 12].Style.Font.Bold = true;

                worksheet.Cells[1, 1, row, 12].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"InventoryStatus_{itemCode}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }

        // ==================================================
        // GET: export the Item Code-wise summary (all items, one row per
        // item code with its total quantity) to a real Excel file.
        // ==================================================
        [HttpGet]
        public IActionResult ExportSummaryToExcel()
        {
            // A split moves qty from the parent onto the split-off rolls (the parent
            // is reduced or closed), so Total Qty sums EVERY roll - parent + split
            // rolls always add up to what was received. Split rolls are only left
            // out of the record count. Balance = Total - Issue + Return.
            var summary = FetchInventoryStatus(null)
                .GroupBy(d => string.IsNullOrWhiteSpace(d.ItemCode) || d.ItemCode == "-" ? "N/A" : d.ItemCode)
                .Select(g => new
                {
                    ItemCode = g.Key,
                    Description = g.Select(x => x.Description)
                                .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n) && n != "-") ?? "-",
                    Records = g.Count(x => !x.IsSplitChild),
                    TotalQty = g.Sum(x => x.QtyMTS),
                    IssueQty = g.Sum(x => x.IssueQty),
                    ReturnQty = g.Sum(x => x.ReturnQty)
                })
                .Select(x => new
                {
                    x.ItemCode,
                    x.Description,
                    x.Records,
                    x.TotalQty,
                    x.IssueQty,
                    x.ReturnQty,
                    BalanceQty = x.TotalQty - x.IssueQty + x.ReturnQty
                })
                .OrderBy(x => x.ItemCode)
                .ToList();

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var ws = package.Workbook.Worksheets.Add("Inventory Summary");

                ws.Cells[1, 1].Value = $"Inventory Status - Item Code-wise Summary - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                ws.Cells[1, 1, 1, 7].Merge = true;
                ws.Cells[1, 1].Style.Font.Bold = true;
                ws.Cells[1, 1].Style.Font.Size = 14;
                ws.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                ws.Cells[2, 1].Value = "Item Code";
                ws.Cells[2, 2].Value = "Item Description";
                ws.Cells[2, 3].Value = "Records";
                ws.Cells[2, 4].Value = "Total Qty (MTS)";
                ws.Cells[2, 5].Value = "Issue Qty";
                ws.Cells[2, 6].Value = "Return Qty";
                ws.Cells[2, 7].Value = "Balance Qty";

                using (var range = ws.Cells[2, 1, 2, 7])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 3;
                decimal totalQty = 0, issueTotal = 0, returnTotal = 0, balanceTotal = 0;
                int totalRecords = 0;
                foreach (var s in summary)
                {
                    ws.Cells[row, 1].Value = s.ItemCode;
                    ws.Cells[row, 2].Value = s.Description;
                    ws.Cells[row, 3].Value = s.Records;
                    ws.Cells[row, 4].Value = s.TotalQty;
                    ws.Cells[row, 5].Value = s.IssueQty;
                    ws.Cells[row, 6].Value = s.ReturnQty;
                    ws.Cells[row, 7].Value = s.BalanceQty;
                    totalQty += s.TotalQty;
                    issueTotal += s.IssueQty;
                    returnTotal += s.ReturnQty;
                    balanceTotal += s.BalanceQty;
                    totalRecords += s.Records;
                    row++;
                }

                ws.Cells[row, 1].Value = "Grand Total";
                ws.Cells[row, 3].Value = totalRecords;
                ws.Cells[row, 4].Value = totalQty;
                ws.Cells[row, 5].Value = issueTotal;
                ws.Cells[row, 6].Value = returnTotal;
                ws.Cells[row, 7].Value = balanceTotal;
                using (var totalRange = ws.Cells[row, 1, row, 7])
                {
                    totalRange.Style.Font.Bold = true;
                    totalRange.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    totalRange.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                ws.Cells[1, 1, row, 7].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"InventoryStatus_Summary_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }
    }
}