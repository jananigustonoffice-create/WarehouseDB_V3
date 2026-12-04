using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace StoresManagementSystem.Controllers
{
    // Analytics & Reports -> Location Scan (Fabric).
    // Scan a Location Ref No (Location.SequenceNumber, e.g. "L00001") and the
    // Factory / Warehouse / Rack / Shell / Bin it decodes to are looked up
    // automatically, then every fabric roll currently sitting at that location
    // (InvoiceItemDetails.LocationRefNo = the scanned code) is listed.
    public class LocationScanController : Controller
    {
        private readonly string _cs;

        public LocationScanController(IConfiguration config)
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
                SELECT iid.SequenceNumber, iid.RollNumber, im.ItemCode, im.ItemName,
                       iid.PONumber, inv.InvoiceNumber, ISNULL(s.SName, '-') AS SupplierName,
                       ISNULL(iid.Status, '-') AS Status, ISNULL(iid.QtyMTS, 0) AS QtyMTS,
                       ISNULL(iid.IssueQty, '0') AS IssueQty, ISNULL(iid.ReturnQty, '0') AS ReturnQty
                FROM InvoiceItemDetails iid
                INNER JOIN ItemMaster im ON iid.ItemID = im.ItemID
                INNER JOIN InvoiceDetails inv ON iid.InvoiceID = inv.InvoiceID
                LEFT JOIN Supplier s ON inv.SCode = s.SCode
                WHERE iid.LocationRefNo = @Ref
                ORDER BY iid.SequenceNumber;", con))
            {
                cmd.Parameters.AddWithValue("@Ref", locationRefNo);
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                {
                    var qty = Convert.ToDecimal(rd["QtyMTS"]);
                    var issue = ParseDecimal(rd["IssueQty"]);
                    var ret = ParseDecimal(rd["ReturnQty"]);
                    var balance = qty - issue + ret;
                    totalQty += balance;
                    items.Add(new
                    {
                        sequenceNumber = rd["SequenceNumber"] as string,
                        rollNumber = rd["RollNumber"] as string,
                        itemCode = rd["ItemCode"] as string,
                        itemName = rd["ItemName"] as string,
                        poNumber = rd["PONumber"] as string,
                        invoiceNumber = rd["InvoiceNumber"] as string,
                        supplierName = rd["SupplierName"] as string,
                        status = rd["Status"] as string,
                        qtyMTS = qty,
                        issueQty = issue,
                        returnQty = ret,
                        balanceQty = balance
                    });
                }
            }

            return Json(new { success = true, location, items, count = items.Count, totalQty });
        }

        private static decimal ParseDecimal(object value)
        {
            if (value == null || value == DBNull.Value) return 0m;
            return decimal.TryParse(value.ToString(), out var d) ? d : 0m;
        }
    }
}
