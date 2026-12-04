using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using OfficeOpenXml;
using StoresManagementSystem.Models.AccessoriesUnloading;

namespace StoresManagementSystem.Controllers
{
    // Inventory Status for Accessories.
    // Balance Qty = UpdateQty - IssuQty
    public class AccessoriesInventoryStatusController : Controller
    {
        private readonly string _cs;

        public AccessoriesInventoryStatusController(IConfiguration config)
        {
            _cs = config.GetConnectionString("DefaultConnection");
        }

        public IActionResult Index()
        {
            // Factory-wise Summary defaults to the logged-in user's own factory
            // (same claim used by AccessoriesWarehouseMapController), but the
            // dropdown still lists every factory so the user can switch freely.
            ViewBag.CurrentUserFactoryCode = User.FindFirst("FactoryCode")?.Value;
            ViewBag.AccReturns = LoadReturns();
            return View(LoadInventory());
        }

        // Returned qty per Factory + Item Code + UOM (AccessoriesReturns, see
        // AccessoriesReturnController). Added to Balance in the summary tabs.
        // Returns that got their own new barcode (ReturnBarcode) are left out:
        // that barcode is an AccessoriesDetails row, already in the stock totals.
        private List<AccessoriesReturnTotal> LoadReturns()
        {
            const string sql = @"
                SELECT FactoryCode, ItemCode, MAX(ItemName) AS ItemName, UOM, SUM(ReturnQty) AS Qty
                FROM AccessoriesReturns
                WHERE ReturnBarcode IS NULL
                GROUP BY FactoryCode, ItemCode, UOM;";

            var list = new List<AccessoriesReturnTotal>();
            using var con = new SqlConnection(_cs);
            con.Open();
            using var cmd = new SqlCommand(sql, con);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                list.Add(new AccessoriesReturnTotal
                {
                    FactoryCode = rd["FactoryCode"] as string,
                    ItemCode = rd["ItemCode"] as string,
                    ItemName = rd["ItemName"] as string,
                    UOM = rd["UOM"] as string,
                    Qty = rd["Qty"] == DBNull.Value ? 0m : Convert.ToDecimal(rd["Qty"])
                });
            }
            return list;
        }

        private List<AccessoriesInventory> LoadInventory()
        {
            const string sql = @"
                SELECT
                    d.SequenceNumber, d.ItemCode, d.ItemName, d.PONumber, d.BatchNo,
                    d.ContainerNo, d.Qty, d.UOM, d.LocationRefNo,
                    d.UpdateQty, d.IssuQty, ISNULL(d.NoCount, 0) AS NoCount,
                    h.InvoiceNumber, h.InvoiceDate, h.SupplierCode, h.FactoryCode,
                    loc.WareHouseCode, loc.RackName, loc.ShellName, loc.BinName, loc.FactoryCode AS LocationFactoryCode
                FROM AccessoriesDetails d
                LEFT JOIN AccessoriesHeaders h ON d.HeaderId = h.Id
                LEFT JOIN Location loc ON d.LocationRefNo = loc.SequenceNumber
                ORDER BY d.Id DESC;";

            var list = new List<AccessoriesInventory>();

            using var con = new SqlConnection(_cs);
            con.Open();
            using var cmd = new SqlCommand(sql, con);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                list.Add(new AccessoriesInventory
                {
                    SequenceNumber = rd["SequenceNumber"] as string,
                    ItemCode = rd["ItemCode"] as string,
                    ItemName = rd["ItemName"] as string,
                    PONumber = rd["PONumber"] as string,
                    BatchNo = rd["BatchNo"] as string,
                    ContainerNo = rd["ContainerNo"] as string,
                    Qty = rd["Qty"] == DBNull.Value ? 0m : Convert.ToDecimal(rd["Qty"]),
                    UOM = rd["UOM"] as string,
                    LocationRefNo = rd["LocationRefNo"] as string,

                    // nvarchar columns -> keep raw, parse in the model
                    UpdateQtyRaw = rd["UpdateQty"] as string,
                    IssuQtyRaw = rd["IssuQty"] as string,
                    NoCount = Convert.ToInt32(rd["NoCount"]),

                    InvoiceNumber = rd["InvoiceNumber"] as string,
                    InvoiceDate = rd["InvoiceDate"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(rd["InvoiceDate"]),
                    SupplierCode = rd["SupplierCode"] as string,
                    FactoryCode = rd["FactoryCode"] as string,
                    WareHouseCode = rd["WareHouseCode"] as string,
                    RackName = rd["RackName"] as string,
                    ShellName = rd["ShellName"] as string,
                    BinName = rd["BinName"] as string,
                    LocationFactoryCode = rd["LocationFactoryCode"] as string
                });
            }
            return list;
        }

        // ==================================================
        // Export whatever rows the user currently has filtered/visible
        // on screen (sent up from the client) to a real Excel file.
        // ==================================================
        public class ExportRowDto
        {
            public string RNumber { get; set; }
            public string ItemCode { get; set; }
            public string ItemName { get; set; }
            public string PONumber { get; set; }
            public decimal ReceivedQty { get; set; }
            public decimal UpdateQty { get; set; }
            public decimal IssuedQty { get; set; }
            public decimal BalanceQty { get; set; }
            public string UOM { get; set; }
            public string Location { get; set; }
            public string Status { get; set; }
            public string InvoiceNumber { get; set; }
            public string Supplier { get; set; }
            public string Factory { get; set; }
        }

        [HttpPost]
        public IActionResult ExportToExcel([FromBody] List<ExportRowDto> rows)
        {
            rows ??= new List<ExportRowDto>();

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("Inventory Status");

                worksheet.Cells[1, 1].Value = $"Accessories Inventory Status - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 14].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "R Number";
                worksheet.Cells[2, 2].Value = "Item Code";
                worksheet.Cells[2, 3].Value = "Item Name";
                worksheet.Cells[2, 4].Value = "PO No";
                worksheet.Cells[2, 5].Value = "Received Qty";
                worksheet.Cells[2, 6].Value = "Update Qty";
                worksheet.Cells[2, 7].Value = "Issued Qty";
                worksheet.Cells[2, 8].Value = "Balance Qty";
                worksheet.Cells[2, 9].Value = "UOM";
                worksheet.Cells[2, 10].Value = "Location";
                worksheet.Cells[2, 11].Value = "Status";
                worksheet.Cells[2, 12].Value = "Invoice";
                worksheet.Cells[2, 13].Value = "Supplier";
                worksheet.Cells[2, 14].Value = "Factory";

                using (var range = worksheet.Cells[2, 1, 2, 14])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 3;
                decimal receivedTotal = 0, updateTotal = 0, issuedTotal = 0, balanceTotal = 0;
                foreach (var r in rows)
                {
                    worksheet.Cells[row, 1].Value = r.RNumber;
                    worksheet.Cells[row, 2].Value = r.ItemCode;
                    worksheet.Cells[row, 3].Value = r.ItemName;
                    worksheet.Cells[row, 4].Value = r.PONumber;
                    worksheet.Cells[row, 5].Value = r.ReceivedQty;
                    worksheet.Cells[row, 6].Value = r.UpdateQty;
                    worksheet.Cells[row, 7].Value = r.IssuedQty;
                    worksheet.Cells[row, 8].Value = r.BalanceQty;
                    worksheet.Cells[row, 9].Value = r.UOM;
                    worksheet.Cells[row, 10].Value = r.Location;
                    worksheet.Cells[row, 11].Value = r.Status;
                    worksheet.Cells[row, 12].Value = r.InvoiceNumber;
                    worksheet.Cells[row, 13].Value = r.Supplier;
                    worksheet.Cells[row, 14].Value = r.Factory;

                    receivedTotal += r.ReceivedQty;
                    updateTotal += r.UpdateQty;
                    issuedTotal += r.IssuedQty;
                    balanceTotal += r.BalanceQty;
                    row++;
                }

                if (rows.Count > 0)
                {
                    worksheet.Cells[row, 4].Value = "Total";
                    worksheet.Cells[row, 5].Value = receivedTotal;
                    worksheet.Cells[row, 6].Value = updateTotal;
                    worksheet.Cells[row, 7].Value = issuedTotal;
                    worksheet.Cells[row, 8].Value = balanceTotal;
                    worksheet.Cells[row, 9].Value = "-";

                    using (var totalRange = worksheet.Cells[row, 1, row, 14])
                    {
                        totalRange.Style.Font.Bold = true;
                        totalRange.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                        totalRange.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                    }
                    row++;
                }

                worksheet.Cells[1, 1, row - 1, 14].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"AccessoriesInventoryStatus_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }

        // ==================================================
        // GET: export the Item Code-wise summary ("All Inventory" tab) -
        // one row per Item Code + UOM with received / update / issued / balance
        // totals. Quantities are grouped per UOM (never M2 + PCS + KG together).
        // ==================================================
        [HttpGet]
        public IActionResult ExportSummaryToExcel()
        {
            // Same rows as the view's "All Inventory" tab (see AccessoriesInventorySummary).
            var summary = AccessoriesInventorySummary.Build(LoadInventory(), LoadReturns(), byFactory: false);

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var ws = package.Workbook.Worksheets.Add("Inventory Summary");

                ws.Cells[1, 1].Value = $"Accessories Inventory Status - Item Code-wise Summary - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                ws.Cells[1, 1, 1, 11].Merge = true;
                ws.Cells[1, 1].Style.Font.Bold = true;
                ws.Cells[1, 1].Style.Font.Size = 14;
                ws.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                ws.Cells[2, 1].Value = "Item Code";
                ws.Cells[2, 2].Value = "Item Name";
                ws.Cells[2, 3].Value = "UOM";
                ws.Cells[2, 4].Value = "Records";
                ws.Cells[2, 5].Value = "Received Qty";
                ws.Cells[2, 6].Value = "Update Qty";
                ws.Cells[2, 7].Value = "Issued Qty";
                ws.Cells[2, 8].Value = "Hold Qty";
                ws.Cells[2, 9].Value = "Reject Qty";
                ws.Cells[2, 10].Value = "Return Qty";
                ws.Cells[2, 11].Value = "Balance Qty";

                using (var range = ws.Cells[2, 1, 2, 11])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 3;
                int totalRecords = 0;
                decimal receivedTotal = 0, updateTotal = 0, issuedTotal = 0, holdTotal = 0, rejectTotal = 0, returnTotal = 0, balanceTotal = 0;
                foreach (var s in summary)
                {
                    ws.Cells[row, 1].Value = s.ItemCode;
                    ws.Cells[row, 2].Value = s.ItemName;
                    ws.Cells[row, 3].Value = s.Uom;
                    ws.Cells[row, 4].Value = s.Records;
                    ws.Cells[row, 5].Value = s.ReceivedQty;
                    ws.Cells[row, 6].Value = s.UpdateQty;
                    ws.Cells[row, 7].Value = s.Issued;
                    ws.Cells[row, 8].Value = s.Hold;
                    ws.Cells[row, 9].Value = s.Reject;
                    ws.Cells[row, 10].Value = s.ReturnQty;
                    ws.Cells[row, 11].Value = s.Balance;
                    totalRecords += s.Records;
                    receivedTotal += s.ReceivedQty;
                    updateTotal += s.UpdateQty;
                    issuedTotal += s.Issued;
                    holdTotal += s.Hold;
                    rejectTotal += s.Reject;
                    returnTotal += s.ReturnQty;
                    balanceTotal += s.Balance;
                    row++;
                }

                ws.Cells[row, 1].Value = "Grand Total";
                ws.Cells[row, 4].Value = totalRecords;
                ws.Cells[row, 5].Value = receivedTotal;
                ws.Cells[row, 6].Value = updateTotal;
                ws.Cells[row, 7].Value = issuedTotal;
                ws.Cells[row, 8].Value = holdTotal;
                ws.Cells[row, 9].Value = rejectTotal;
                ws.Cells[row, 10].Value = returnTotal;
                ws.Cells[row, 11].Value = balanceTotal;
                using (var totalRange = ws.Cells[row, 1, row, 11])
                {
                    totalRange.Style.Font.Bold = true;
                    totalRange.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    totalRange.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                ws.Cells[1, 1, row, 11].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"AccessoriesInventoryStatus_Summary_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }

        // ==================================================
        // GET: export the Factory-wise Item Code summary - one row per
        // Factory + Item Code + UOM. Factory is the item's EffectiveFactoryCode
        // (physical Location.FactoryCode, falling back to the receiving
        // invoice's FactoryCode only when not yet stored), so the same Item
        // Code stored across two factories shows up as two separate rows.
        // Pass factoryCode to restrict the export to a single factory.
        // ==================================================
        [HttpGet]
        public IActionResult ExportFactorySummaryToExcel(string factoryCode)
        {
            // Same rows as the view's Factory-wise Summary tab (see AccessoriesInventorySummary).
            var summary = AccessoriesInventorySummary.Build(LoadInventory(), LoadReturns(), byFactory: true);

            if (!string.IsNullOrWhiteSpace(factoryCode))
                summary = summary.Where(x => string.Equals(x.Factory, factoryCode.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var ws = package.Workbook.Worksheets.Add("Factory Summary");

                var title = string.IsNullOrWhiteSpace(factoryCode)
                    ? $"Accessories Inventory - All Factories Item Code Summary - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}"
                    : $"Accessories Inventory - Factory {factoryCode.Trim()} Item Code Summary - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                ws.Cells[1, 1].Value = title;
                ws.Cells[1, 1, 1, 11].Merge = true;
                ws.Cells[1, 1].Style.Font.Bold = true;
                ws.Cells[1, 1].Style.Font.Size = 14;
                ws.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                ws.Cells[2, 1].Value = "Factory";
                ws.Cells[2, 2].Value = "Item Code";
                ws.Cells[2, 3].Value = "Item Name";
                ws.Cells[2, 4].Value = "UOM";
                ws.Cells[2, 5].Value = "Qty";
                ws.Cells[2, 6].Value = "Update Qty";
                ws.Cells[2, 7].Value = "Issue Qty";
                ws.Cells[2, 8].Value = "Hold Qty";
                ws.Cells[2, 9].Value = "Reject Qty";
                ws.Cells[2, 10].Value = "Return Qty";
                ws.Cells[2, 11].Value = "Balance Qty";

                using (var range = ws.Cells[2, 1, 2, 11])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 3;
                decimal qtyTotal = 0, updateTotal = 0, issuedTotal = 0, holdTotal = 0, rejectTotal = 0, returnTotal = 0, balanceTotal = 0;
                foreach (var s in summary)
                {
                    ws.Cells[row, 1].Value = s.Factory;
                    ws.Cells[row, 2].Value = s.ItemCode;
                    ws.Cells[row, 3].Value = s.ItemName;
                    ws.Cells[row, 4].Value = s.Uom;
                    ws.Cells[row, 5].Value = s.ReceivedQty;
                    ws.Cells[row, 6].Value = s.UpdateQty;
                    ws.Cells[row, 7].Value = s.Issued;
                    ws.Cells[row, 8].Value = s.Hold;
                    ws.Cells[row, 9].Value = s.Reject;
                    ws.Cells[row, 10].Value = s.ReturnQty;
                    ws.Cells[row, 11].Value = s.Balance;
                    qtyTotal += s.ReceivedQty;
                    updateTotal += s.UpdateQty;
                    issuedTotal += s.Issued;
                    holdTotal += s.Hold;
                    rejectTotal += s.Reject;
                    returnTotal += s.ReturnQty;
                    balanceTotal += s.Balance;
                    row++;
                }

                ws.Cells[row, 1].Value = "Grand Total";
                ws.Cells[row, 5].Value = qtyTotal;
                ws.Cells[row, 6].Value = updateTotal;
                ws.Cells[row, 7].Value = issuedTotal;
                ws.Cells[row, 8].Value = holdTotal;
                ws.Cells[row, 9].Value = rejectTotal;
                ws.Cells[row, 10].Value = returnTotal;
                ws.Cells[row, 11].Value = balanceTotal;
                using (var totalRange = ws.Cells[row, 1, row, 11])
                {
                    totalRange.Style.Font.Bold = true;
                    totalRange.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    totalRange.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                ws.Cells[1, 1, row, 11].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileNameSuffix = string.IsNullOrWhiteSpace(factoryCode) ? "AllFactories" : factoryCode.Trim();
                string fileName = $"AccessoriesFactorySummary_{fileNameSuffix}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }
    }
}