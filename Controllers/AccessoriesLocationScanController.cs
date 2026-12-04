using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace StoresManagementSystem.Controllers
{
    // Analytics & Reports -> Location Scan (Accessories).
    // Scan a Location Ref No (Location.SequenceNumber, e.g. "L00001") and the
    // Factory / Warehouse / Rack / Shell / Bin it decodes to are looked up
    // automatically, then every accessory barcode currently sitting at that
    // location (AccessoriesDetails.LocationRefNo = the scanned code) is listed.
    public class AccessoriesLocationScanController : Controller
    {
        private readonly string _cs;

        public AccessoriesLocationScanController(IConfiguration config)
        {
            _cs = config.GetConnectionString("DefaultConnection");
        }

        public IActionResult Index() => View();

        [HttpGet]
        public IActionResult ScanLocation(string locationRefNo)
        {
            locationRefNo = (locationRefNo ?? "").Trim();
            if (locationRefNo.Length == 0)
                return Json(new { success = false, message = "Scan or type a Location Ref No." });

            using var con = new SqlConnection(_cs);
            con.Open();

            object location = null;
            using (var cmd = new SqlCommand(@"
                SELECT l.SequenceNumber, l.FactoryCode, f.FactoryName,
                       l.WareHouseCode, w.WareHouseName,
                       l.RackName, l.ShellName, l.BinName
                FROM Location l
                LEFT JOIN Factory f ON f.FactoryCode = l.FactoryCode
                LEFT JOIN WareHouse w ON w.WareHouseCode = l.WareHouseCode
                WHERE l.SequenceNumber = @Ref AND l.ActiveStatus = 1 AND l.IsDeleted = 0;", con))
            {
                cmd.Parameters.AddWithValue("@Ref", locationRefNo);
                using var rd = cmd.ExecuteReader();
                if (rd.Read())
                {
                    location = new
                    {
                        locationRefNo = rd["SequenceNumber"] as string,
                        factoryCode = rd["FactoryCode"] as string,
                        factoryName = rd["FactoryName"] as string,
                        wareHouseCode = rd["WareHouseCode"] as string,
                        wareHouseName = rd["WareHouseName"] as string,
                        rackName = rd["RackName"] as string,
                        shellName = rd["ShellName"] as string,
                        binName = rd["BinName"] as string
                    };
                }
            }

            if (location == null)
                return Json(new { success = false, message = $"Location Ref No '{locationRefNo}' not found." });

            var items = new List<object>();
            decimal totalQty = 0;
            using (var cmd = new SqlCommand(@"
                SELECT d.SequenceNumber, d.ItemCode, d.ItemName, d.PONumber, d.BatchNo,
                       d.ContainerNo, d.UOM, d.Qty, d.UpdateQty, d.IssuQty, ISNULL(d.NoCount, 0) AS NoCount,
                       ISNULL((SELECT SUM(r.ReturnQty) FROM AccessoriesReturns r WHERE r.RefNo = d.SequenceNumber AND r.ReturnBarcode IS NULL), 0) AS ReturnQty,
                       h.InvoiceNumber, ISNULL(s.SName, '-') AS SupplierName
                FROM AccessoriesDetails d
                LEFT JOIN AccessoriesHeaders h ON d.HeaderId = h.Id
                LEFT JOIN Supplier s ON h.SupplierCode = s.SCode
                WHERE d.LocationRefNo = @Ref
                ORDER BY d.SequenceNumber;", con))
            {
                cmd.Parameters.AddWithValue("@Ref", locationRefNo);
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                {
                    var qty = Convert.ToDecimal(rd["Qty"]);
                    var updateRaw = rd["UpdateQty"] as string;
                    var issuRaw = rd["IssuQty"] as string;
                    // UpdateQty/IssuQty are nvarchar(50). Same rule as
                    // AccessoriesInventory.BaseQty: UpdateQty if it's above 0 or
                    // this is a split parent (UpdateQty = qty left after split),
                    // else the originally received Qty.
                    var updateQty = ParseQty(updateRaw);
                    var baseQty = updateQty > 0 || Convert.ToInt32(rd["NoCount"]) > 0 ? updateQty : qty;
                    var balance = baseQty - ParseQty(issuRaw) + Convert.ToDecimal(rd["ReturnQty"]);
                    totalQty += balance;
                    items.Add(new
                    {
                        sequenceNumber = rd["SequenceNumber"] as string,
                        itemCode = rd["ItemCode"] as string,
                        itemName = rd["ItemName"] as string,
                        poNumber = rd["PONumber"] as string,
                        batchNo = rd["BatchNo"] as string,
                        containerNo = rd["ContainerNo"] as string,
                        uom = rd["UOM"] as string,
                        invoiceNumber = rd["InvoiceNumber"] as string,
                        supplierName = rd["SupplierName"] as string,
                        qty,
                        balanceQty = balance
                    });
                }
            }

            return Json(new { success = true, location, items, count = items.Count, totalQty });
        }

        private static decimal ParseQty(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return 0m;
            var t = s.Trim().Replace(",", "");
            return decimal.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0m;
        }
    }
}
