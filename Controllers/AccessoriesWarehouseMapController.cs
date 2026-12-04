using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using OfficeOpenXml;
using StoresManagementSystem.Models.AccessoriesUnloading;

namespace StoresManagementSystem.Controllers
{
    // Graphical warehouse / dwelling-location map for Accessories.
    // Nothing is loaded until the user picks a Factory Code.
    // Only that factory's warehouses are drawn.
    public class AccessoriesWarehouseMapController : Controller
    {
        private readonly string _cs;

        public AccessoriesWarehouseMapController(IConfiguration config)
        {
            _cs = config.GetConnectionString("DefaultConnection");
        }

        public IActionResult Index(string factoryCode, string warehouseCode)
        {
            // Default to the logged-in user's own factory, but the dropdown still
            // lists every factory so any of them can be picked instead.
            var effectiveFactoryCode = string.IsNullOrWhiteSpace(factoryCode)
                ? User.FindFirst("FactoryCode")?.Value
                : factoryCode;

            var vm = new WarehouseMapViewModel
            {
                FactoryCodes = LoadFactoryCodes(),
                SelectedFactoryCode = string.IsNullOrWhiteSpace(effectiveFactoryCode) ? null : effectiveFactoryCode.Trim(),
                SelectedWarehouseCode = string.IsNullOrWhiteSpace(warehouseCode) ? null : warehouseCode.Trim()
            };

            // No auto-select: blank state until the user chooses.
            if (vm.HasSelection)
            {
                vm.Warehouses = LoadWarehouses(vm.SelectedFactoryCode);
                vm.Racks = LoadRacks(vm.SelectedFactoryCode, vm.SelectedWarehouseCode);
            }

            return View(vm);
        }

        // GET: /AccessoriesWarehouseMap/ExportToExcel?factoryCode=
        // One row per stored item across every rack/bin for this factory.
        [HttpGet]
        public IActionResult ExportToExcel(string factoryCode, string warehouseCode)
        {
            var racks = string.IsNullOrWhiteSpace(factoryCode) ? new List<MapRack>() : LoadRacks(factoryCode.Trim(), warehouseCode);

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("Warehouse Map");

                worksheet.Cells[1, 1].Value = $"Warehouse Map - {factoryCode} - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 10].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "Warehouse";
                worksheet.Cells[2, 2].Value = "Rack";
                worksheet.Cells[2, 3].Value = "Shell";
                worksheet.Cells[2, 4].Value = "Bin";
                worksheet.Cells[2, 5].Value = "Seq. No";
                worksheet.Cells[2, 6].Value = "Item Code";
                worksheet.Cells[2, 7].Value = "Item Name";
                worksheet.Cells[2, 8].Value = "PO Number";
                worksheet.Cells[2, 9].Value = "UOM";
                worksheet.Cells[2, 10].Value = "Balance Qty";

                using (var range = worksheet.Cells[2, 1, 2, 10])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 3;
                foreach (var rack in racks)
                {
                    foreach (var bin in rack.Bins)
                    {
                        foreach (var item in bin.LiveItems)
                        {
                            worksheet.Cells[row, 1].Value = bin.WareHouseDisplay;
                            worksheet.Cells[row, 2].Value = bin.RackName;
                            worksheet.Cells[row, 3].Value = bin.ShellName;
                            worksheet.Cells[row, 4].Value = bin.BinLabel;
                            worksheet.Cells[row, 5].Value = item.SequenceNumber;
                            worksheet.Cells[row, 6].Value = item.ItemCode;
                            worksheet.Cells[row, 7].Value = item.ItemName;
                            worksheet.Cells[row, 8].Value = item.PONumber;
                            worksheet.Cells[row, 9].Value = item.UOM;
                            worksheet.Cells[row, 10].Value = item.BalanceQty;

                            row++;
                        }
                    }
                }

                worksheet.Cells[1, 1, Math.Max(row - 1, 2), 10].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"WarehouseMap_{factoryCode}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }

        // GET: /AccessoriesWarehouseMap/GetItemCodes?factoryCode=&search=
        // Item Code dropdown/type-ahead for the Item-wise Location tab.
        [HttpGet]
        public IActionResult GetItemCodes(string factoryCode, string search)
        {
            var list = new List<object>();
            if (string.IsNullOrWhiteSpace(factoryCode)) return Json(list);

            const string sql = @"
                SELECT LTRIM(RTRIM(ad.ItemCode)) AS ItemCode, MAX(ad.ItemName) AS ItemName
                FROM AccessoriesDetails ad
                INNER JOIN AccessoriesHeaders ah ON ad.HeaderId = ah.Id
                WHERE LTRIM(RTRIM(ah.FactoryCode)) = @FactoryCode
                  AND ad.ItemCode IS NOT NULL AND LTRIM(RTRIM(ad.ItemCode)) <> ''
                  AND (@search IS NULL
                       OR ad.ItemCode LIKE '%' + @search + '%'
                       OR ad.ItemName LIKE '%' + @search + '%')
                GROUP BY LTRIM(RTRIM(ad.ItemCode))
                ORDER BY ItemCode;";

            using var con = new SqlConnection(_cs);
            con.Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@FactoryCode", factoryCode.Trim());
            cmd.Parameters.AddWithValue("@search", string.IsNullOrWhiteSpace(search) ? (object)DBNull.Value : search.Trim());
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                list.Add(new
                {
                    itemCode = rd["ItemCode"] as string,
                    itemName = rd["ItemName"] as string
                });
            }
            return Json(list);
        }

        // GET: /AccessoriesWarehouseMap/GetItemLocations?factoryCode=&itemCode=
        // Every location currently holding this item, oldest receiving invoice
        // first (FIFO) - rank 1 is what should be released first.
        [HttpGet]
        public IActionResult GetItemLocations(string factoryCode, string itemCode)
        {
            var rows = LoadItemLocations(factoryCode, itemCode);
            return Json(rows);
        }

        private List<ItemLocationRow> LoadItemLocations(string factoryCode, string itemCode)
        {
            var result = new List<ItemLocationRow>();
            if (string.IsNullOrWhiteSpace(factoryCode) || string.IsNullOrWhiteSpace(itemCode))
                return result;

            const string sql = @"
                SELECT
                    LTRIM(RTRIM(ad.LocationRefNo)) AS LocationRefNo,
                    loc.WareHouseCode, loc.RackName, loc.ShellName, loc.BinName,
                    ad.SequenceNumber, ad.PONumber, ad.BatchNo, ad.ContainerNo, ad.UOM,
                    ad.Qty, ad.UpdateQty, ad.IssuQty, ISNULL(ad.NoCount, 0) AS NoCount, ah.InvoiceDate,
                    ISNULL((SELECT SUM(r.ReturnQty) FROM AccessoriesReturns r WHERE r.RefNo = ad.SequenceNumber AND r.ReturnBarcode IS NULL), 0) AS ReturnQty
                FROM AccessoriesDetails ad
                INNER JOIN AccessoriesHeaders ah ON ad.HeaderId = ah.Id
                LEFT JOIN Location loc ON LTRIM(RTRIM(loc.SequenceNumber)) = LTRIM(RTRIM(ad.LocationRefNo))
                WHERE LTRIM(RTRIM(ah.FactoryCode)) = @FactoryCode
                  AND LTRIM(RTRIM(ad.ItemCode)) = @ItemCode
                  AND ad.LocationRefNo IS NOT NULL AND LTRIM(RTRIM(ad.LocationRefNo)) <> ''
                ORDER BY ah.InvoiceDate ASC, ad.Id ASC;";

            using var con = new SqlConnection(_cs);
            con.Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@FactoryCode", factoryCode.Trim());
            cmd.Parameters.AddWithValue("@ItemCode", itemCode.Trim());
            using var rd = cmd.ExecuteReader();

            while (rd.Read())
            {
                // Same balance rule as the map bins / Inventory Status (MapItem.BalanceQty).
                var balance = new MapItem
                {
                    Qty = rd["Qty"] == DBNull.Value ? 0m : Convert.ToDecimal(rd["Qty"]),
                    UpdateQtyRaw = rd["UpdateQty"] as string,
                    IssuQtyRaw = rd["IssuQty"] as string,
                    ReturnQty = Convert.ToDecimal(rd["ReturnQty"]),
                    NoCount = Convert.ToInt32(rd["NoCount"])
                }.BalanceQty;
                if (balance <= 0) continue; // nothing left here to release

                var locRef = rd["LocationRefNo"] as string;
                var parts = new List<string>();
                foreach (var p in new[] { rd["WareHouseCode"] as string, rd["RackName"] as string, rd["ShellName"] as string, rd["BinName"] as string })
                    if (!string.IsNullOrWhiteSpace(p)) parts.Add(p.Trim());

                result.Add(new ItemLocationRow
                {
                    LocationRefNo = locRef,
                    LocationDisplay = parts.Count > 0 ? string.Join(" / ", parts) : locRef,
                    SequenceNumber = rd["SequenceNumber"] as string,
                    PONumber = rd["PONumber"] as string,
                    BatchNo = rd["BatchNo"] as string,
                    ContainerNo = rd["ContainerNo"] as string,
                    UOM = rd["UOM"] as string,
                    BalanceQty = balance,
                    ReceivedDate = rd["InvoiceDate"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(rd["InvoiceDate"])
                });
            }

            // Already ordered FIFO by the query; rank is just position + 1.
            for (int i = 0; i < result.Count; i++)
                result[i].Rank = i + 1;

            return result;
        }

        private static decimal ParseQty(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return 0m;
            var t = s.Trim().Replace(",", "");
            return decimal.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0m;
        }

        // -------------------- data access --------------------

        private List<string> LoadFactoryCodes()
        {
            // Lists every configured factory (not just ones with accessories data
            // already recorded), so a factory is selectable as soon as it exists.
            const string sql = @"
                SELECT LTRIM(RTRIM(f.FactoryCode)) AS FactoryCode
                FROM Factory f
                WHERE f.FactoryCode IS NOT NULL
                  AND LTRIM(RTRIM(f.FactoryCode)) <> ''
                ORDER BY FactoryCode;";

            var list = new List<string>();

            using var con = new SqlConnection(_cs);
            con.Open();
            using var cmd = new SqlCommand(sql, con);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
                list.Add(rd["FactoryCode"] as string);

            return list;
        }

        private List<WarehouseOption> LoadWarehouses(string factoryCode)
        {
            const string sql = @"
                SELECT WareHouseCode, WareHouseName
                FROM WareHouse
                WHERE LTRIM(RTRIM(FactoryCode)) = @FactoryCode
                ORDER BY WareHouseCode;";

            var list = new List<WarehouseOption>();

            using var con = new SqlConnection(_cs);
            con.Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@FactoryCode", factoryCode ?? "");
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                list.Add(new WarehouseOption
                {
                    WareHouseCode = rd["WareHouseCode"] as string,
                    WareHouseName = rd["WareHouseName"] as string
                });
            }

            return list;
        }

        private List<MapRack> LoadRacks(string factoryCode, string warehouseCode = null)
        {
            // 1) Bins limited to THIS factory's warehouses (CML -> CML-WH001, CFL -> CFL-WH001).
            //    If your Location table has its own FactoryCode column, replace the WHERE line with:
            //        WHERE LTRIM(RTRIM(loc.FactoryCode)) = @FactoryCode
            // 2) Stock pre-filtered to this factory in a subquery, then LEFT JOINed,
            //    so empty bins still render and no other factory's rows leak in.
            // 3) Both sides of the location key are TRIMmed - untrimmed keys were why
            //    occupied bins were showing up as empty.
            const string sql = @"
                SELECT
                    loc.SequenceNumber AS LocRef,
                    loc.WareHouseCode, wh.WareHouseName, loc.RackName, loc.ShellName, loc.BinName,
                    d.SequenceNumber, d.ItemCode, d.ItemName, d.PONumber, d.BatchNo,
                    d.UOM, d.Qty, d.UpdateQty, d.IssuQty, d.NoCount, d.ReturnQty
                FROM Location loc
                LEFT JOIN WareHouse wh ON wh.WareHouseCode = loc.WareHouseCode
                LEFT JOIN (
                    -- Split-off child barcodes (R...-1) are included: they hold their own
                    -- stock and the parent's UpdateQty was reduced by the split qty.
                    SELECT ad.SequenceNumber, ad.ItemCode, ad.ItemName, ad.PONumber, ad.BatchNo,
                           ad.UOM, ad.Qty, ad.UpdateQty, ad.IssuQty, ISNULL(ad.NoCount, 0) AS NoCount,
                           LTRIM(RTRIM(ad.LocationRefNo)) AS LocKey,
                           ISNULL((SELECT SUM(r.ReturnQty) FROM AccessoriesReturns r WHERE r.RefNo = ad.SequenceNumber AND r.ReturnBarcode IS NULL), 0) AS ReturnQty
                    FROM AccessoriesDetails ad
                    INNER JOIN AccessoriesHeaders ah ON ad.HeaderId = ah.Id
                    WHERE LTRIM(RTRIM(ah.FactoryCode)) = @FactoryCode
                      AND ad.LocationRefNo IS NOT NULL
                      AND LTRIM(RTRIM(ad.LocationRefNo)) <> ''
                ) d ON d.LocKey = LTRIM(RTRIM(loc.SequenceNumber))
                WHERE loc.WareHouseCode LIKE @FactoryCode + '%'
                  AND (@WarehouseCode = '' OR loc.WareHouseCode = @WarehouseCode)
                ORDER BY loc.WareHouseCode, loc.RackName, loc.ShellName, loc.BinName;";

            var bins = new Dictionary<string, MapBin>(StringComparer.OrdinalIgnoreCase);

            using (var con = new SqlConnection(_cs))
            {
                con.Open();
                using var cmd = new SqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@FactoryCode", factoryCode ?? "");
                cmd.Parameters.AddWithValue("@WarehouseCode", string.IsNullOrWhiteSpace(warehouseCode) ? "" : warehouseCode.Trim());
                using var rd = cmd.ExecuteReader();

                while (rd.Read())
                {
                    var locRef = (rd["LocRef"] as string)?.Trim();
                    if (string.IsNullOrWhiteSpace(locRef)) continue;

                    if (!bins.TryGetValue(locRef, out var bin))
                    {
                        bin = new MapBin
                        {
                            LocationRefNo = locRef,
                            WareHouseCode = rd["WareHouseCode"] as string,
                            WareHouseName = rd["WareHouseName"] as string,
                            RackName = rd["RackName"] as string,
                            ShellName = rd["ShellName"] as string,
                            BinName = rd["BinName"] as string
                        };
                        bins[locRef] = bin;
                    }

                    // No matching stock line -> just an empty bin
                    if (rd["ItemCode"] == DBNull.Value && rd["SequenceNumber"] == DBNull.Value)
                        continue;

                    bin.Items.Add(new MapItem
                    {
                        SequenceNumber = rd["SequenceNumber"] as string,
                        ItemCode = rd["ItemCode"] as string,
                        ItemName = rd["ItemName"] as string,
                        PONumber = rd["PONumber"] as string,
                        BatchNo = rd["BatchNo"] as string,
                        UOM = rd["UOM"] as string,
                        Qty = rd["Qty"] == DBNull.Value ? 0m : Convert.ToDecimal(rd["Qty"]),
                        UpdateQtyRaw = rd["UpdateQty"] as string,
                        IssuQtyRaw = rd["IssuQty"] as string,
                        ReturnQty = Convert.ToDecimal(rd["ReturnQty"]),
                        NoCount = rd["NoCount"] == DBNull.Value ? 0 : Convert.ToInt32(rd["NoCount"])
                    });
                }
            }

            return bins.Values
                .GroupBy(b => new
                {
                    Wh = (b.WareHouseCode ?? "").Trim(),
                    Rack = (b.RackName ?? "").Trim()
                })
                .Select(g => new MapRack
                {
                    WareHouseCode = g.Key.Wh,
                    WareHouseName = g.First().WareHouseName,
                    RackName = g.Key.Rack,
                    Bins = g.OrderBy(b => b.SortKey, StringComparer.OrdinalIgnoreCase).ToList()
                })
                .OrderBy(r => r.WareHouseCode)
                .ThenBy(r => MapBin.NaturalKey(r.RackName), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}