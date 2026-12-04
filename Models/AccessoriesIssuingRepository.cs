using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using OfficeOpenXml;
using StoresManagementSystem.Models.AccessoriesIssuing;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace StoresManagementSystem.Data
{
    public class AccessoriesIssuingRepository
    {
        private readonly string _cs;

        public AccessoriesIssuingRepository(IConfiguration config)
        {
            _cs = config.GetConnectionString("DefaultConnection");
        }

        private SqlConnection Open()
        {
            var con = new SqlConnection(_cs);
            con.Open();
            return con;
        }

        // --------------------------------------------------------------------
        // Diagnostic: real column types for the given tables. Used to trace
        // "converting nvarchar to numeric" errors to the exact column without
        // needing SSMS - hit /AccessoriesIssuing/DebugSchema in the browser.
        // --------------------------------------------------------------------
        public List<object> GetTableColumnInfo(params string[] tableNames)
        {
            var list = new List<object>();
            const string sql = @"
                SELECT TABLE_NAME, COLUMN_NAME, DATA_TYPE, CHARACTER_MAXIMUM_LENGTH, NUMERIC_PRECISION, NUMERIC_SCALE, ORDINAL_POSITION
                FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_NAME IN (SELECT value FROM STRING_SPLIT(@tables, ','))
                ORDER BY TABLE_NAME, ORDINAL_POSITION;";

            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@tables", string.Join(",", tableNames));
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                list.Add(new
                {
                    Table = rd["TABLE_NAME"] as string,
                    Column = rd["COLUMN_NAME"] as string,
                    Type = rd["DATA_TYPE"] as string,
                    MaxLength = rd["CHARACTER_MAXIMUM_LENGTH"] == DBNull.Value ? (int?)null : Convert.ToInt32(rd["CHARACTER_MAXIMUM_LENGTH"]),
                    Precision = rd["NUMERIC_PRECISION"] == DBNull.Value ? (int?)null : Convert.ToInt32(rd["NUMERIC_PRECISION"]),
                    Scale = rd["NUMERIC_SCALE"] == DBNull.Value ? (int?)null : Convert.ToInt32(rd["NUMERIC_SCALE"])
                });
            }
            return list;
        }

        private static decimal Dec(object v) => v == DBNull.Value || v == null ? 0m : Convert.ToDecimal(v);
        private static decimal? NullDec(object v) => v == DBNull.Value || v == null ? (decimal?)null : Convert.ToDecimal(v);
        private static int? NullInt(object v) => v == DBNull.Value || v == null ? (int?)null : Convert.ToInt32(v);

        // --------------------------------------------------------------------
        // Factory dropdown  (shows FactoryCode)
        // --------------------------------------------------------------------
        public List<FactoryItem> GetFactories()
        {
            var list = new List<FactoryItem>();
            // Address/Telephone/Email are added to dbo.Factory on demand (see
            // EnsureSchema below, same idempotent pattern used everywhere else in
            // this app) - needed here to print the dispatch note header.
            const string sql = @"SELECT FactoryCode, FactoryName, Address, Telephone, Email
                                 FROM Factory
                                 ORDER BY FactoryCode;";

            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                list.Add(new FactoryItem
                {
                    FactoryCode = rd["FactoryCode"] as string,
                    FactoryName = rd["FactoryName"] as string,
                    Address = rd["Address"] as string,
                    Telephone = rd["Telephone"] as string,
                    Email = rd["Email"] as string
                });
            }
            return list;
        }

        // --------------------------------------------------------------------
        // Buyer PO search/select  (BuyerPO + Style for autofill)
        // --------------------------------------------------------------------
        public List<PurchaseOrderItem> GetPurchaseOrders(string search = null)
        {
            var list = new List<PurchaseOrderItem>();
            // Unioned with MaterialRequirementMasters so PO Numbers that only
            // came in via the "Material Requirement and Allocation Chart" excel
            // upload also show up in the PO Number dropdown.
            // Every column is explicitly cast to NVARCHAR: if POMasters.BuyerPO
            // / Style happen to be a numeric column type in this database,
            // SQL Server's UNION type precedence would otherwise silently try
            // to convert the nvarchar side to numeric and overflow.
            const string sql = @"
                SELECT DISTINCT BuyerPO, Style, Buyer FROM (
                    SELECT CAST(BuyerPO AS NVARCHAR(50)) AS BuyerPO,
                           CAST(Style AS NVARCHAR(50)) AS Style,
                           CAST(Buyer AS NVARCHAR(100)) AS Buyer
                    FROM POMasters
                    UNION
                    SELECT CAST(PONumber AS NVARCHAR(50)) AS BuyerPO,
                           CAST(Style AS NVARCHAR(50)) AS Style,
                           CAST(NULL AS NVARCHAR(100)) AS Buyer
                    FROM MaterialRequirementMasters
                ) x
                WHERE (@search IS NULL OR BuyerPO LIKE '%' + @search + '%')
                ORDER BY BuyerPO;";

            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@search", (object)search ?? DBNull.Value);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                list.Add(new PurchaseOrderItem
                {
                    BuyerPO = rd["BuyerPO"] as string,
                    Style = rd["Style"] as string,
                    Buyer = rd["Buyer"] as string
                });
            }
            return list;
        }

        /// <summary>Style for a given Buyer PO (autofill). Falls back to the
        /// uploaded Material Requirement data when the PO isn't in POMasters.</summary>
        public string GetStyleByPO(string buyerPO)
        {
            // BuyerPO / PONumber are compared as NVARCHAR explicitly - if
            // POMasters.BuyerPO happens to be a numeric column type in this
            // database, comparing it directly to the @po string parameter
            // would otherwise make SQL Server try to convert @po to numeric
            // and overflow on any non-numeric-shaped value.
            const string sql = @"
                SELECT TOP 1 Style FROM (
                    SELECT TOP 1 CAST(Style AS NVARCHAR(50)) AS Style
                    FROM POMasters WHERE CAST(BuyerPO AS NVARCHAR(50)) = @po
                    UNION ALL
                    SELECT TOP 1 Style FROM MaterialRequirementMasters WHERE PONumber = @po
                ) x;";
            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@po", (object)buyerPO ?? DBNull.Value);
            var result = cmd.ExecuteScalar();
            return result == null || result == DBNull.Value ? null : result.ToString();
        }

        // --------------------------------------------------------------------
        // Material Requirement dropdowns: Style / Colour options for a given
        // PO Number, sourced from the uploaded "Material Requirement and
        // Allocation Chart" excel data.
        // --------------------------------------------------------------------
        public List<string> GetMRStyles(string po)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(po)) return list;

            // The PO field can hold several comma-separated POs (one style is
            // often shared by many POs) - offer the styles of every one of them.
            var pos = SplitPOs(po);
            if (pos.Count == 0) return list;

            var names = pos.Select((_, i) => "@po" + i).ToList();
            var inList = string.Join(",", names);
            // POMasters styles are included too, so a PO that isn't in the
            // uploaded chart still offers its style; typing one by hand always works.
            var sql = $@"SELECT DISTINCT Style FROM (
                             SELECT Style FROM MaterialRequirementMasters WHERE PONumber IN ({inList})
                             UNION
                             SELECT CAST(Style AS NVARCHAR(50)) FROM POMasters WHERE CAST(BuyerPO AS NVARCHAR(50)) IN ({inList})
                         ) x WHERE Style IS NOT NULL AND LTRIM(RTRIM(Style)) <> '' ORDER BY Style;";
            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            for (int i = 0; i < pos.Count; i++) cmd.Parameters.AddWithValue(names[i], pos[i]);
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) list.Add(rd.GetString(0));
            return list;
        }

        /// <summary>Every known style (uploaded chart + POMasters) for the Style dropdown.</summary>
        public List<string> GetAllStyles()
        {
            var list = new List<string>();
            const string sql = @"SELECT DISTINCT Style FROM (
                                     SELECT Style FROM MaterialRequirementMasters
                                     UNION
                                     SELECT CAST(Style AS NVARCHAR(50)) FROM POMasters
                                 ) x WHERE Style IS NOT NULL AND LTRIM(RTRIM(Style)) <> '' ORDER BY Style;";
            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) list.Add(rd.GetString(0));
            return list;
        }

        /// <summary>The POs that carry a given style (one style is often on many POs).</summary>
        public List<string> GetPOsByStyle(string style)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(style)) return list;
            const string sql = @"SELECT DISTINCT PO FROM (
                                     SELECT PONumber AS PO FROM MaterialRequirementMasters WHERE Style = @style
                                     UNION
                                     SELECT CAST(BuyerPO AS NVARCHAR(50)) FROM POMasters WHERE CAST(Style AS NVARCHAR(50)) = @style
                                 ) x WHERE PO IS NOT NULL AND LTRIM(RTRIM(PO)) <> '' ORDER BY PO;";
            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@style", style.Trim());
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) list.Add(rd.GetString(0));
            return list;
        }

        private static List<string> SplitPOs(string po) =>
            (po ?? "").Split(new[] { ',', '/', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim()).Where(p => p.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        public List<string> GetMRColours(string po, string style)
        {
            var list = new List<string>();
            var pos = SplitPOs(po);
            if (pos.Count == 0 && string.IsNullOrWhiteSpace(style)) return list;
            var names = pos.Select((_, i) => "@po" + i).ToList();

            // Style alone is enough (Style is picked first); PO(s), when typed,
            // narrow it further.
            var poFilter = pos.Count == 0 ? "1 = 1" : $"PONumber IN ({string.Join(",", names)})";
            var sql = $@"SELECT DISTINCT Colour FROM MaterialRequirementMasters
                                  WHERE {poFilter}
                                    AND (@style IS NULL OR Style = @style)
                                  ORDER BY Colour;";
            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            for (int i = 0; i < pos.Count; i++) cmd.Parameters.AddWithValue(names[i], pos[i]);
            cmd.Parameters.AddWithValue("@style", string.IsNullOrWhiteSpace(style) ? (object)DBNull.Value : style.Trim());
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) list.Add(rd.GetString(0));
            return list;
        }

        // --------------------------------------------------------------------
        // R Number dropdown: every SequenceNumber in AccessoriesDetails.
        // No search  -> full list (page load, fills the datalist).
        // With search -> contains-match, for the type-ahead.
        // --------------------------------------------------------------------
        public List<RNumberSuggestItem> GetRNumbers(string search = null)
        {
            var list = new List<RNumberSuggestItem>();
            const string sql = @"
                SELECT d.SequenceNumber,
                       MAX(d.ItemCode) AS ItemCode,
                       MAX(d.ItemName) AS ItemName
                FROM AccessoriesDetails d
                WHERE d.SequenceNumber IS NOT NULL
                  AND LTRIM(RTRIM(d.SequenceNumber)) <> ''
                  AND (@search IS NULL OR d.SequenceNumber LIKE '%' + @search + '%')
                GROUP BY d.SequenceNumber
                ORDER BY d.SequenceNumber;";

            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@search",
                string.IsNullOrWhiteSpace(search) ? (object)DBNull.Value : search.Trim());

            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                list.Add(new RNumberSuggestItem
                {
                    RNumber = rd["SequenceNumber"] as string,
                    ItemCode = rd["ItemCode"] as string,
                    ItemName = rd["ItemName"] as string
                });
            }
            return list;
        }

        // --------------------------------------------------------------------
        // Autofill for a selected / typed R Number.
        //
        //   AccessoriesDetails -> ItemCode, ItemName, UOM, Qty, UpdateQty, IssuQty
        //   ColorMasters       -> ColorName   (ColorMasters.ColorId = d.ColorId)
        //   SizeMasters        -> SizeCode    (SizeMasters.SizeID   = d.SizeId)
        // --------------------------------------------------------------------
        public RNumberLookupResult LookupRNumber(string rNumber)
        {
            const string sql = @"
                SELECT TOP 1
                    d.Id AS SourceDetailId,
                    d.SequenceNumber,
                    d.ItemCode,
                    d.ItemName,
                    d.UOM,
                    d.ColorId,
                    d.SizeId,
                    d.Qty,
                    d.UpdateQty,
                    d.IssuQty,
                    ISNULL(d.NoCount, 0) AS NoCount,
                    ISNULL((SELECT SUM(r.ReturnQty) FROM AccessoriesReturns r
                            WHERE r.RefNo = d.SequenceNumber AND r.ReturnBarcode IS NULL), 0) AS ReturnQty,
                    c.ColorName,
                    s.SizeCode
                FROM AccessoriesDetails d
                LEFT JOIN ColorMasters c ON c.ColorId = d.ColorId
                LEFT JOIN SizeMasters  s ON s.SizeID  = d.SizeId
                WHERE d.SequenceNumber = @rnumber
                ORDER BY d.Id DESC;";

            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@rnumber", (object)rNumber ?? DBNull.Value);

            using var rd = cmd.ExecuteReader();
            if (!rd.Read())
            {
                return new RNumberLookupResult
                {
                    Found = false,
                    Message = $"Ref No '{rNumber}' not found."
                };
            }

            return new RNumberLookupResult
            {
                Found = true,
                SourceDetailId = Convert.ToInt32(rd["SourceDetailId"]),
                RNumber = rd["SequenceNumber"] as string,
                ItemCode = rd["ItemCode"] as string,
                ItemName = rd["ItemName"] as string,
                UOM = rd["UOM"] as string,
                ColorId = NullInt(rd["ColorId"]),
                ColorName = rd["ColorName"] as string,
                SizeId = NullInt(rd["SizeId"]),
                SizeCode = rd["SizeCode"] as string,
                Qty = Dec(rd["Qty"]),
                UpdateQty = NullDec(rd["UpdateQty"]),
                IssuQty = NullDec(rd["IssuQty"]),
                ReturnQty = Dec(rd["ReturnQty"]),
                IsSplitParent = Convert.ToInt32(rd["NoCount"]) > 0
            };
        }

        // --------------------------------------------------------------------
        // Barcode Mismatch: apply the physical-count correction for each line.
        //
        //   newUpdateQty = baseQty + ExcessQty - ShortQty
        //
        // where baseQty is the currently recorded Update Qty, or the received
        // Qty if never counted (0 = "not counted", same convention as the
        // issue screen). Rejected if the result would go below zero.
        //
        // Excess(+) ALSO gets a printable child barcode - "ACC<factory>E<7 digits>"
        // (its own counter, distinct from the Split screen's "{parent}-{n}"
        // numbering) so the surplus units can be physically tagged and read as
        // "excess" at a glance. This is a LABEL only: the child row is not
        // subtracted from the parent (unlike a real Split) because the
        // parent's Update Qty already grew by ExcessQty above. Logged to
        // AccessoriesExcessHistory for reprint/pagination.
        // --------------------------------------------------------------------
        public BarcodeMismatchResult SaveBarcodeMismatch(BarcodeMismatchSubmitModel model, string updatedBy)
        {
            const string readRow = @"
                SELECT d.Qty,
                       TRY_CONVERT(DECIMAL(18,2), d.UpdateQty) AS UpdateQty,
                       ISNULL(d.NoCount, 0) AS NoCount,
                       d.HeaderId, d.PONumber, d.BatchNo, d.ContainerNo, d.ColorId, d.SizeId, d.ContainerId,
                       d.LocationRefNo, d.LocationCode, d.UOM,
                       c.ColorName, sz.SizeCode,
                       h.InvoiceNumber, h.InvoiceDate, h.FactoryCode, h.ImpNo, h.SupplierCode, h.BuyerCode
                FROM AccessoriesDetails d WITH (UPDLOCK, ROWLOCK)
                LEFT JOIN AccessoriesHeaders h ON h.Id = d.HeaderId
                LEFT JOIN ColorMasters c ON c.ColorId = d.ColorId
                LEFT JOIN SizeMasters sz ON sz.SizeID = d.SizeId
                WHERE d.Id = @SourceDetailId;";

            const string updateParent = @"
                UPDATE AccessoriesDetails
                SET UpdateQty = CONVERT(NVARCHAR(50), @NewUpdateQty),
                    ModifiedBy = @ModifiedBy,
                    LastUpdated = GETDATE()
                WHERE Id = @SourceDetailId;";

            const string insertChild = @"
                INSERT INTO AccessoriesDetails
                    (HeaderId, PONumber, BatchNo, ContainerNo, ColorId, SizeId, ContainerId,
                     ItemCode, ItemName, UOM, Qty, SequenceNumber, LocationRefNo, LocationCode,
                     UpdateQty, IssuQty, NoCount, ModifiedBy, LastUpdated)
                VALUES
                    (@HeaderId, @PONumber, @BatchNo, @ContainerNo, @ColorId, @SizeId, @ContainerId,
                     @ItemCode, @ItemName, @UOM, @Qty, @NewSeq, @LocationRefNo, @LocationCode,
                     @UpdateQty, '0', 0, @ModifiedBy, GETDATE());";

            const string insertHistory = @"
                INSERT INTO AccessoriesExcessHistory
                    (ParentRNumber, ChildRNumber, ItemCode, ItemName, ColorName, SizeCode,
                     PONumber, BatchNo, ContainerNo, UOM, ExcessQty,
                     InvoiceNumber, InvoiceDate, ImpNo, FactoryCode, SupplierName, BuyerName,
                     CreatedBy, CreatedDate, Printed)
                VALUES
                    (@ParentRNumber, @ChildRNumber, @ItemCode, @ItemName, @ColorName, @SizeCode,
                     @PONumber, @BatchNo, @ContainerNo, @UOM, @ExcessQty,
                     @InvoiceNumber, @InvoiceDate, @ImpNo, @FactoryCode, @SupplierName, @BuyerName,
                     @CreatedBy, GETDATE(), 0);
                SELECT CAST(SCOPE_IDENTITY() AS int);";

            var result = new BarcodeMismatchResult { Success = true };
            var supplierNameCache = new Dictionary<string, string>();
            var buyerNameCache = new Dictionary<string, string>();

            using var con = Open();
            using var tx = con.BeginTransaction();
            try
            {
                var affected = 0;
                foreach (var line in model.Lines)
                {
                    if (!line.SourceDetailId.HasValue) continue;
                    var net = line.ExcessQty - line.ShortQty;
                    if (net == 0m) continue;

                    decimal systemQty = 0m;
                    decimal? recordedQty = null;
                    var isSplitParent = false;
                    int headerId = 0;
                    string poNumber = null, batchNo = null, containerNo = null, locationRefNo = null, locationCode = null, uom = null;
                    int? colorId = null, sizeId = null, containerId = null;
                    string colorName = null, sizeCode = null;
                    string invoiceNumber = null, invoiceDate = null, factoryCode = null, impNo = null, supplierCode = null, buyerCode = null;

                    using (var cmd = new SqlCommand(readRow, con, tx))
                    {
                        cmd.Parameters.AddWithValue("@SourceDetailId", line.SourceDetailId.Value);
                        using var rd = cmd.ExecuteReader();
                        if (!rd.Read())
                            throw new InvalidOperationException($"Ref No {line.RNumber} no longer exists.");
                        systemQty = Dec(rd["Qty"]);
                        recordedQty = NullDec(rd["UpdateQty"]);
                        isSplitParent = Convert.ToInt32(rd["NoCount"]) > 0;
                        headerId = Convert.ToInt32(rd["HeaderId"]);
                        poNumber = rd["PONumber"] as string;
                        batchNo = rd["BatchNo"] as string;
                        containerNo = rd["ContainerNo"] as string;
                        colorId = NullInt(rd["ColorId"]);
                        sizeId = NullInt(rd["SizeId"]);
                        containerId = NullInt(rd["ContainerId"]);
                        locationRefNo = rd["LocationRefNo"] as string;
                        locationCode = rd["LocationCode"] as string;
                        uom = rd["UOM"] as string;
                        colorName = rd["ColorName"] as string;
                        sizeCode = rd["SizeCode"] as string;
                        invoiceNumber = rd["InvoiceNumber"] as string;
                        invoiceDate = rd["InvoiceDate"] == DBNull.Value ? null : Convert.ToDateTime(rd["InvoiceDate"]).ToString("dd-MM-yyyy");
                        factoryCode = rd["FactoryCode"] as string;
                        impNo = rd["ImpNo"] as string;
                        supplierCode = rd["SupplierCode"] as string;
                        buyerCode = rd["BuyerCode"] as string;
                    }

                    // Split parent: Update Qty is what's left after splitting (0 = real 0).
                    var baseQty = (recordedQty.HasValue && (recordedQty.Value > 0m || isSplitParent)) ? recordedQty.Value : systemQty;
                    var newQty = baseQty + net;
                    if (newQty < 0m)
                        throw new InvalidOperationException(
                            $"Short {line.ShortQty:0.##} for Ref No {line.RNumber} is larger than the available qty ({baseQty:0.##}).");

                    string excessRNumber = null;
                    if (line.ExcessQty > 0m)
                    {
                        if (string.IsNullOrWhiteSpace(factoryCode))
                            throw new InvalidOperationException(
                                $"Cannot create an excess barcode for Ref No {line.RNumber} - its factory code is unknown.");

                        var childRNumber = NextExcessSequenceNumber(con, tx, factoryCode.Trim());
                        excessRNumber = childRNumber;

                        using (var ins = new SqlCommand(insertChild, con, tx))
                        {
                            ins.Parameters.AddWithValue("@HeaderId", headerId);
                            ins.Parameters.AddWithValue("@PONumber", (object)poNumber ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@BatchNo", (object)batchNo ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@ContainerNo", (object)containerNo ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@ColorId", (object)colorId ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@SizeId", (object)sizeId ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@ContainerId", (object)containerId ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@ItemCode", (object)line.ItemCode ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@ItemName", (object)line.ItemName ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@UOM", (object)uom ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@Qty", line.ExcessQty);
                            ins.Parameters.AddWithValue("@NewSeq", childRNumber);
                            ins.Parameters.AddWithValue("@LocationRefNo", (object)locationRefNo ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@LocationCode", (object)locationCode ?? DBNull.Value);
                            ins.Parameters.AddWithValue("@UpdateQty", line.ExcessQty.ToString(CultureInfo.InvariantCulture));
                            ins.Parameters.AddWithValue("@ModifiedBy", (object)updatedBy ?? DBNull.Value);
                            ins.ExecuteNonQuery();
                        }

                        string supplierName = ResolveName(con, tx, supplierNameCache, supplierCode, "SELECT SName FROM Supplier WHERE SCode = @Code;");
                        string buyerName = ResolveName(con, tx, buyerNameCache, buyerCode, "SELECT BName FROM Buyer WHERE BCode = @Code;");

                        int historyId;
                        using (var hist = new SqlCommand(insertHistory, con, tx))
                        {
                            hist.Parameters.AddWithValue("@ParentRNumber", line.RNumber);
                            hist.Parameters.AddWithValue("@ChildRNumber", childRNumber);
                            hist.Parameters.AddWithValue("@ItemCode", (object)line.ItemCode ?? DBNull.Value);
                            hist.Parameters.AddWithValue("@ItemName", (object)line.ItemName ?? DBNull.Value);
                            hist.Parameters.AddWithValue("@ColorName", (object)colorName ?? DBNull.Value);
                            hist.Parameters.AddWithValue("@SizeCode", (object)sizeCode ?? DBNull.Value);
                            hist.Parameters.AddWithValue("@PONumber", (object)poNumber ?? DBNull.Value);
                            hist.Parameters.AddWithValue("@BatchNo", (object)batchNo ?? DBNull.Value);
                            hist.Parameters.AddWithValue("@ContainerNo", (object)containerNo ?? DBNull.Value);
                            hist.Parameters.AddWithValue("@UOM", (object)uom ?? DBNull.Value);
                            hist.Parameters.AddWithValue("@ExcessQty", line.ExcessQty);
                            hist.Parameters.AddWithValue("@InvoiceNumber", (object)invoiceNumber ?? DBNull.Value);
                            hist.Parameters.AddWithValue("@InvoiceDate", (object)invoiceDate ?? DBNull.Value);
                            hist.Parameters.AddWithValue("@ImpNo", (object)impNo ?? DBNull.Value);
                            hist.Parameters.AddWithValue("@FactoryCode", (object)factoryCode ?? DBNull.Value);
                            hist.Parameters.AddWithValue("@SupplierName", (object)supplierName ?? DBNull.Value);
                            hist.Parameters.AddWithValue("@BuyerName", (object)buyerName ?? DBNull.Value);
                            hist.Parameters.AddWithValue("@CreatedBy", (object)updatedBy ?? DBNull.Value);
                            historyId = (int)hist.ExecuteScalar();
                        }

                        result.ExcessBarcodes.Add(new ExcessBarcodeData
                        {
                            Id = historyId,
                            ParentRNumber = line.RNumber,
                            SequenceNumber = childRNumber,
                            ItemCode = line.ItemCode,
                            ItemName = line.ItemName,
                            ColorName = colorName,
                            SizeName = sizeCode,
                            PONumber = poNumber,
                            BatchNo = batchNo,
                            ContainerNo = containerNo,
                            UOM = uom,
                            Qty = line.ExcessQty,
                            InvoiceNumber = invoiceNumber,
                            InvoiceDate = invoiceDate,
                            ImpNo = impNo,
                            FactoryCode = factoryCode,
                            SupplierName = supplierName,
                            BuyerName = buyerName
                        });
                    }

                    using (var upd = new SqlCommand(updateParent, con, tx))
                    {
                        upd.Parameters.AddWithValue("@SourceDetailId", line.SourceDetailId.Value);
                        upd.Parameters.AddWithValue("@NewUpdateQty", newQty);
                        upd.Parameters.AddWithValue("@ModifiedBy", (object)updatedBy ?? DBNull.Value);
                        affected += upd.ExecuteNonQuery();
                    }

                    // Keep a record of the correction (Barcodewise Log) - UpdateQty
                    // itself only holds the latest value. Table: Program.cs.
                    using (var log = new SqlCommand(@"
                        IF OBJECT_ID('dbo.AccessoriesQtyAdjustLog', 'U') IS NOT NULL
                            INSERT INTO AccessoriesQtyAdjustLog
                                (RNumber, ItemCode, OldQty, ExcessQty, ShortQty, NewQty, ExcessRNumber, AdjustedBy, AdjustedOn)
                            VALUES (@RNumber, @ItemCode, @OldQty, @ExcessQty, @ShortQty, @NewQty, @ExcessRNumber, @By, GETDATE());", con, tx))
                    {
                        log.Parameters.AddWithValue("@RNumber", (object)line.RNumber ?? DBNull.Value);
                        log.Parameters.AddWithValue("@ItemCode", (object)line.ItemCode ?? DBNull.Value);
                        log.Parameters.AddWithValue("@OldQty", baseQty);
                        log.Parameters.AddWithValue("@ExcessQty", line.ExcessQty);
                        log.Parameters.AddWithValue("@ShortQty", line.ShortQty);
                        log.Parameters.AddWithValue("@NewQty", newQty);
                        log.Parameters.AddWithValue("@ExcessRNumber", (object)excessRNumber ?? DBNull.Value);
                        log.Parameters.AddWithValue("@By", (object)updatedBy ?? DBNull.Value);
                        log.ExecuteNonQuery();
                    }
                }

                tx.Commit();

                var parts = new List<string>();
                if (affected > 0)
                    parts.Add(affected == 1 ? "1 stock line corrected" : $"{affected} stock lines corrected");
                if (result.ExcessBarcodes.Count > 0)
                    parts.Add(result.ExcessBarcodes.Count == 1 ? "1 excess barcode ready to print" : $"{result.ExcessBarcodes.Count} excess barcodes ready to print");
                result.Message = parts.Count > 0 ? string.Join(", ", parts) + "." : "No changes to save.";
                return result;
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }

        // Small per-code cache so a batch of Excess corrections against the same
        // supplier/buyer only looks each one up once.
        private static string ResolveName(SqlConnection con, SqlTransaction tx, Dictionary<string, string> cache, string code, string sql)
        {
            if (string.IsNullOrWhiteSpace(code)) return null;
            if (cache.TryGetValue(code, out var cached)) return cached;

            using var cmd = new SqlCommand(sql, con, tx);
            cmd.Parameters.AddWithValue("@Code", code);
            var name = cmd.ExecuteScalar() as string ?? code;
            cache[code] = name;
            return name;
        }

        // Next free "ACC<factory>E<7 digits>" excess barcode. Same shape as the
        // normal R-Number (AccessoriesController.GenerateUniqueSequenceNumber)
        // with an 'E' after the factory code so it reads as excess at a glance
        // and stays dash-free - a dash would make Inventory Status treat it as a
        // split child and leave its qty out of received totals.
        //
        // MAX-of-existing + range lock, matching GetNextSequenceNumberForFactory;
        // the UNIQUE index on SequenceNumber is the hard backstop.
        private static string NextExcessSequenceNumber(SqlConnection con, SqlTransaction tx, string factoryCode)
        {
            string prefix = $"ACC{factoryCode}E";
            const string sql = @"
                SELECT ISNULL(MAX(TRY_CONVERT(BIGINT, SUBSTRING(SequenceNumber, @PrefixLen + 1, 50))), CAST(0 AS BIGINT))
                FROM AccessoriesDetails WITH (UPDLOCK, HOLDLOCK)
                WHERE SequenceNumber LIKE @Like
                  AND LEN(SequenceNumber) > @PrefixLen
                  AND SUBSTRING(SequenceNumber, @PrefixLen + 1, 50) NOT LIKE '%[^0-9]%';";

            using var cmd = new SqlCommand(sql, con, tx);
            cmd.Parameters.AddWithValue("@PrefixLen", prefix.Length);
            cmd.Parameters.AddWithValue("@Like", prefix.Replace("[", "[[]") + "%");
            var max = Convert.ToInt64(cmd.ExecuteScalar());
            return prefix + (max + 1).ToString("D7");
        }

        // --------------------------------------------------------------------
        // Excess History (Barcode Mismatch tab): paginated list of excess
        // barcodes created via SaveBarcodeMismatch, newest first, optionally
        // narrowed by a Created Date range.
        // --------------------------------------------------------------------
        public ExcessHistoryPage GetExcessHistory(DateTime? from, DateTime? to, int page, int pageSize)
        {
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 10;

            var whereSql = "WHERE 1 = 1";
            if (from.HasValue) whereSql += " AND CreatedDate >= @From";
            if (to.HasValue) whereSql += " AND CreatedDate <= @To";

            using var con = Open();

            int totalCount;
            using (var countCmd = new SqlCommand($"SELECT COUNT(*) FROM AccessoriesExcessHistory {whereSql};", con))
            {
                if (from.HasValue) countCmd.Parameters.AddWithValue("@From", from.Value.Date);
                if (to.HasValue) countCmd.Parameters.AddWithValue("@To", to.Value.Date.AddDays(1).AddTicks(-1));
                totalCount = Convert.ToInt32(countCmd.ExecuteScalar());
            }

            var items = new List<ExcessHistoryItem>();
            var listSql = $@"
                SELECT Id, ParentRNumber, ChildRNumber, ItemCode, ItemName, ColorName, SizeCode,
                       PONumber, BatchNo, ContainerNo, UOM, ExcessQty,
                       InvoiceNumber, InvoiceDate, ImpNo, FactoryCode, SupplierName, BuyerName,
                       CreatedBy, CreatedDate, Printed, PrintedOn, PrintedBy
                FROM AccessoriesExcessHistory
                {whereSql}
                ORDER BY Id DESC
                OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;";
            using (var cmd = new SqlCommand(listSql, con))
            {
                if (from.HasValue) cmd.Parameters.AddWithValue("@From", from.Value.Date);
                if (to.HasValue) cmd.Parameters.AddWithValue("@To", to.Value.Date.AddDays(1).AddTicks(-1));
                cmd.Parameters.AddWithValue("@Offset", (page - 1) * pageSize);
                cmd.Parameters.AddWithValue("@PageSize", pageSize);
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                {
                    items.Add(new ExcessHistoryItem
                    {
                        Id = Convert.ToInt32(rd["Id"]),
                        ParentRNumber = rd["ParentRNumber"] as string,
                        SequenceNumber = rd["ChildRNumber"] as string,
                        ItemCode = rd["ItemCode"] as string,
                        ItemName = rd["ItemName"] as string,
                        ColorName = rd["ColorName"] as string,
                        SizeName = rd["SizeCode"] as string,
                        PONumber = rd["PONumber"] as string,
                        BatchNo = rd["BatchNo"] as string,
                        ContainerNo = rd["ContainerNo"] as string,
                        UOM = rd["UOM"] as string,
                        Qty = Dec(rd["ExcessQty"]),
                        InvoiceNumber = rd["InvoiceNumber"] as string,
                        InvoiceDate = rd["InvoiceDate"] as string,
                        ImpNo = rd["ImpNo"] as string,
                        FactoryCode = rd["FactoryCode"] as string,
                        SupplierName = rd["SupplierName"] as string,
                        BuyerName = rd["BuyerName"] as string,
                        CreatedBy = rd["CreatedBy"] as string,
                        CreatedDate = Convert.ToDateTime(rd["CreatedDate"]),
                        Printed = Convert.ToBoolean(rd["Printed"]),
                        PrintedOn = rd["PrintedOn"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(rd["PrintedOn"]),
                        PrintedBy = rd["PrintedBy"] as string
                    });
                }
            }

            return new ExcessHistoryPage { Data = items, Page = page, PageSize = pageSize, TotalCount = totalCount };
        }

        // --------------------------------------------------------------------
        // Marks the given AccessoriesExcessHistory rows Printed - called the
        // moment the print modal's Print button is clicked (same UX as the
        // Split screen), so there's no separate "mark printed" step for the user.
        // --------------------------------------------------------------------
        public int MarkExcessPrinted(List<int> ids, string printedBy)
        {
            if (ids == null || ids.Count == 0) return 0;

            using var con = Open();
            var paramNames = new List<string>();
            using var cmd = new SqlCommand { Connection = con };
            for (int i = 0; i < ids.Count; i++)
            {
                var p = "@id" + i;
                paramNames.Add(p);
                cmd.Parameters.AddWithValue(p, ids[i]);
            }
            cmd.Parameters.AddWithValue("@PrintedBy", (object)printedBy ?? DBNull.Value);
            cmd.CommandText = $@"
                UPDATE AccessoriesExcessHistory
                SET Printed = 1, PrintedOn = GETDATE(), PrintedBy = @PrintedBy
                WHERE Id IN ({string.Join(",", paramNames)});";
            return cmd.ExecuteNonQuery();
        }

        // --------------------------------------------------------------------
        // Save the issue (header + details) in one transaction.
        // Returns the new header Id and, for InterFactory, the auto-generated
        // Issue Number (see below) - null for Production, which already has
        // its own mandatory, user-entered MRN Number to search/reprint by.
        // --------------------------------------------------------------------
        public (int HeaderId, string IssueNumber) SaveIssue(AccessoriesIssueSubmitModel model, string createdBy)
        {
            using var con = Open();
            using var tx = con.BeginTransaction();
            try
            {
                // Uses MRColour (not "Colour") - AccessoriesIssuingHeaders may
                // already have had an unrelated numeric "Colour" column before
                // this feature existed, so a distinct name avoids colliding
                // with it and hitting a text-into-numeric conversion error.
                const string insHeader = @"
                    INSERT INTO AccessoriesIssuingHeaders
                        (IssueType, FactoryCode, ToFactoryCode, MRNNumber, LineNumber, PONumber, Style, MRColour, NoOfPackages, IssueDate, CreatedBy, CreatedDate)
                    VALUES
                        (@IssueType, @FactoryCode, @ToFactoryCode, @MRNNumber, @LineNo, @PONumber, @Style, @Colour, @NoOfPackages, @IssueDate, @CreatedBy, GETDATE());
                    SELECT CAST(SCOPE_IDENTITY() AS int);";

                int headerId;
                using (var cmd = new SqlCommand(insHeader, con, tx))
                {
                    cmd.Parameters.AddWithValue("@IssueType", (object)model.IssueType ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@FactoryCode", (object)model.FactoryCode ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@ToFactoryCode",
                        string.IsNullOrWhiteSpace(model.ToFactoryCode) ? (object)DBNull.Value : model.ToFactoryCode);
                    cmd.Parameters.AddWithValue("@MRNNumber", (object)model.MRNNumber ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@LineNo",
                        string.IsNullOrWhiteSpace(model.LineNo) ? (object)DBNull.Value : model.LineNo);
                    cmd.Parameters.AddWithValue("@PONumber", (object)model.PONumber ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@Style", (object)model.Style ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@Colour",
                        string.IsNullOrWhiteSpace(model.Colour) ? (object)DBNull.Value : model.Colour);
                    cmd.Parameters.AddWithValue("@NoOfPackages",
                        string.IsNullOrWhiteSpace(model.NoOfPackages) ? (object)DBNull.Value : Trunc(model.NoOfPackages.Trim(), 1000));
                    cmd.Parameters.AddWithValue("@IssueDate", (object)(model.IssueDate ?? DateTime.Today));
                    cmd.Parameters.AddWithValue("@CreatedBy", (object)createdBy ?? DBNull.Value);
                    headerId = (int)cmd.ExecuteScalar();
                }

                foreach (var ps in (model.PoStyles ?? new List<IssuePoStyle>())
                    .Where(p => !string.IsNullOrWhiteSpace(p.PONumber) || !string.IsNullOrWhiteSpace(p.Style) || !string.IsNullOrWhiteSpace(p.Colour)))
                {
                    using var insPs = new SqlCommand(
                        "INSERT INTO AccessoriesIssuingPOStyles (HeaderId, PONumber, Style, Colour) VALUES (@HeaderId, @PO, @Style, @Colour);", con, tx);
                    insPs.Parameters.AddWithValue("@HeaderId", headerId);
                    insPs.Parameters.AddWithValue("@PO", string.IsNullOrWhiteSpace(ps.PONumber) ? (object)DBNull.Value : Trunc(ps.PONumber.Trim(), 100));
                    insPs.Parameters.AddWithValue("@Style", string.IsNullOrWhiteSpace(ps.Style) ? (object)DBNull.Value : Trunc(ps.Style.Trim(), 100));
                    insPs.Parameters.AddWithValue("@Colour", string.IsNullOrWhiteSpace(ps.Colour) ? (object)DBNull.Value : Trunc(ps.Colour.Trim(), 300));
                    insPs.ExecuteNonQuery();
                }

                // InterFactory transfers have no MRN Number, so there was
                // nothing to search/reprint a missed download by. Derived from
                // the header's own identity (unique, no separate sequence
                // table needed) and written back onto the row it names.
                string issueNumber = null;
                if (string.Equals(model.IssueType, "InterFactory", StringComparison.OrdinalIgnoreCase))
                {
                    issueNumber = "TRF-" + headerId.ToString("D6");
                    using var updIssueNo = new SqlCommand(
                        "UPDATE AccessoriesIssuingHeaders SET IssueNumber = @IssueNumber WHERE Id = @HeaderId;", con, tx);
                    updIssueNo.Parameters.AddWithValue("@IssueNumber", issueNumber);
                    updIssueNo.Parameters.AddWithValue("@HeaderId", headerId);
                    updIssueNo.ExecuteNonQuery();
                }

                const string insDetail = @"
                    INSERT INTO AccessoriesIssuingDetails
                        (HeaderId, SourceDetailId, RNumber, ItemCode, ItemName, UOM,
                         ColorId, ColorName, SizeId, SizeCode, Qty, UpdateQty, IssuQty, Remark)
                    VALUES
                        (@HeaderId, @SourceDetailId, @RNumber, @ItemCode, @ItemName, @UOM,
                         @ColorId, @ColorName, @SizeId, @SizeCode, @Qty, @UpdateQty, @IssuQty, @Remark);";

                // Also push the issued qty back onto the source stock line.
                // AccessoriesDetails.IssuQty / UpdateQty are stored as
                // NVARCHAR(50), not numeric, so the existing value has to be
                // TRY_CONVERT'd to a decimal before doing arithmetic on it
                // (a bare "nvarchar + decimal" errors with "Arithmetic
                // overflow error converting nvarchar to data type numeric"
                // whenever the stored text doesn't fit whatever precision
                // SQL Server infers for the add) - the result is converted
                // back to text to match the column's real type.
                // UpdateQty is NOT written here: the issue screen only displays
                // it (read-only), and writing back the value the screen loaded
                // overwrote any Split / Barcode Mismatch done while the screen
                // was open - e.g. a split's reduced UpdateQty got restored to
                // the pre-split value, inflating the parent's balance.
                const string updSource = @"
                    UPDATE AccessoriesDetails
                    SET IssuQty  = CONVERT(NVARCHAR(50), ISNULL(TRY_CONVERT(DECIMAL(18,2), IssuQty), 0) + @IssuQty),
                        ModifiedBy = @ModifiedBy,
                        LastUpdated = GETDATE()
                    WHERE Id = @SourceDetailId;";

                // Re-checked against the live row inside the same transaction
                // (not just trusted from the client) so a stale screen, or two
                // people issuing the same R Number at once, can't push the
                // issued total past what's actually available.
                const string checkAvailable = @"
                    SELECT Qty,
                           TRY_CONVERT(DECIMAL(18,2), UpdateQty) AS UpdateQty,
                           ISNULL(TRY_CONVERT(DECIMAL(18,2), IssuQty), 0) AS IssuQty,
                           ISNULL(NoCount, 0) AS NoCount,
                           ISNULL((SELECT SUM(r.ReturnQty) FROM AccessoriesReturns r
                                   WHERE r.RefNo = AccessoriesDetails.SequenceNumber
                                     AND r.ReturnBarcode IS NULL), 0) AS ReturnQty
                    FROM AccessoriesDetails WITH (UPDLOCK, ROWLOCK)
                    WHERE Id = @SourceDetailId;";

                foreach (var line in model.Lines)
                {
                    if (line.SourceDetailId.HasValue)
                    {
                        decimal qty = 0, issuedSoFar = 0, returnedQty = 0;
                        decimal? updateQty = null;
                        var isSplitParent = false;
                        using (var chk = new SqlCommand(checkAvailable, con, tx))
                        {
                            chk.Parameters.AddWithValue("@SourceDetailId", line.SourceDetailId.Value);
                            using var rd = chk.ExecuteReader();
                            if (rd.Read())
                            {
                                qty = Dec(rd["Qty"]);
                                updateQty = NullDec(rd["UpdateQty"]);
                                issuedSoFar = Dec(rd["IssuQty"]);
                                isSplitParent = Convert.ToInt32(rd["NoCount"]) > 0;
                                returnedQty = Dec(rd["ReturnQty"]);
                            }
                        }

                        // UpdateQty is a barcode-recount correction; 0 means no
                        // correction was recorded (not "counted zero"), so
                        // fall back to the originally received Qty - except on a
                        // split parent, where UpdateQty is the qty left after
                        // splitting (0 = everything was split off).
                        var available = (updateQty.HasValue && (updateQty.Value > 0 || isSplitParent))
                            ? updateQty.Value : qty;
                        // Returned qty (AccessoriesReturns against this barcode)
                        // is back on the shelf, so it can be issued again.
                        var remaining = Math.Max(available - issuedSoFar + returnedQty, 0);
                        if (line.IssuQty > remaining)
                        {
                            throw new InvalidOperationException(
                                $"Issue Qty exceeds available stock for Ref No {line.RNumber}. " +
                                $"Already issued: {issuedSoFar:0.##}, Returned: {returnedQty:0.##}, Available: {available:0.##}. " +
                                $"You can issue up to {remaining:0.##} more.");
                        }
                    }

                    using (var cmd = new SqlCommand(insDetail, con, tx))
                    {
                        cmd.Parameters.AddWithValue("@HeaderId", headerId);
                        cmd.Parameters.AddWithValue("@SourceDetailId", (object)line.SourceDetailId ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@RNumber", (object)line.RNumber ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@ItemCode", (object)line.ItemCode ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@ItemName", (object)line.ItemName ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@UOM", (object)line.UOM ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@ColorId", (object)line.ColorId ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@ColorName", (object)line.ColorName ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@SizeId", (object)line.SizeId ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@SizeCode", (object)line.SizeCode ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Qty", line.Qty);
                        cmd.Parameters.AddWithValue("@UpdateQty", (object)line.UpdateQty ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@IssuQty", line.IssuQty);
                        cmd.Parameters.AddWithValue("@Remark",
                            string.IsNullOrWhiteSpace(line.Remark) ? (object)DBNull.Value : Trunc(line.Remark.Trim(), 500));
                        cmd.ExecuteNonQuery();
                    }

                    if (line.SourceDetailId.HasValue)
                    {
                        using var upd = new SqlCommand(updSource, con, tx);
                        upd.Parameters.AddWithValue("@SourceDetailId", line.SourceDetailId.Value);
                        upd.Parameters.AddWithValue("@IssuQty", line.IssuQty);
                        upd.Parameters.AddWithValue("@UpdateQty", (object)line.UpdateQty ?? DBNull.Value);
                        upd.Parameters.AddWithValue("@ModifiedBy", (object)createdBy ?? DBNull.Value);
                        upd.ExecuteNonQuery();
                    }
                }

                tx.Commit();
                return (headerId, issueNumber);
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }

        // --------------------------------------------------------------------
        // Re-fetches an already-confirmed issue (by AccessoriesIssuingHeaders.Id)
        // so its dispatch note / stores issuing note PDF can be regenerated
        // later - e.g. if it was missed at confirm time - from the saved data
        // rather than the live form.
        // --------------------------------------------------------------------
        public AccessoriesIssueSubmitModel GetSavedIssue(int headerId)
        {
            using var con = Open();

            AccessoriesIssueSubmitModel header = null;
            const string headerSql = @"
                SELECT IssueType, FactoryCode, ToFactoryCode, MRNNumber, IssueNumber, LineNumber, PONumber, Style, MRColour, NoOfPackages, IssueDate
                FROM AccessoriesIssuingHeaders
                WHERE Id = @HeaderId;";
            using (var cmd = new SqlCommand(headerSql, con))
            {
                cmd.Parameters.AddWithValue("@HeaderId", headerId);
                using var rd = cmd.ExecuteReader();
                if (rd.Read())
                {
                    header = new AccessoriesIssueSubmitModel
                    {
                        IssueType = rd["IssueType"] as string,
                        FactoryCode = rd["FactoryCode"] as string,
                        ToFactoryCode = rd["ToFactoryCode"] as string,
                        MRNNumber = rd["MRNNumber"] as string,
                        IssueNumber = rd["IssueNumber"] as string,
                        LineNo = rd["LineNumber"] as string,
                        PONumber = rd["PONumber"] as string,
                        Style = rd["Style"] as string,
                        Colour = rd["MRColour"] as string,
                        NoOfPackages = rd["NoOfPackages"] as string,
                        IssueDate = rd["IssueDate"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(rd["IssueDate"])
                    };
                }
            }

            if (header == null)
                return null;

            using (var cmd = new SqlCommand(
                "SELECT PONumber, Style, Colour FROM AccessoriesIssuingPOStyles WHERE HeaderId = @HeaderId ORDER BY Id;", con))
            {
                cmd.Parameters.AddWithValue("@HeaderId", headerId);
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                    header.PoStyles.Add(new IssuePoStyle { PONumber = rd["PONumber"] as string, Style = rd["Style"] as string, Colour = rd["Colour"] as string });
            }
            // Issues confirmed before multi-PO existed have no pair rows - fall
            // back to the header's own PO / Style so their reprint still lists them.
            if (header.PoStyles.Count == 0 &&
                (!string.IsNullOrWhiteSpace(header.PONumber) || !string.IsNullOrWhiteSpace(header.Style)))
                header.PoStyles.Add(new IssuePoStyle { PONumber = header.PONumber, Style = header.Style, Colour = header.Colour });

            const string detailSql = @"
                SELECT SourceDetailId, RNumber, ItemCode, ItemName, UOM, ColorId, ColorName, SizeId, SizeCode, Qty, UpdateQty, IssuQty, Remark
                FROM AccessoriesIssuingDetails
                WHERE HeaderId = @HeaderId
                ORDER BY Id;";
            using (var cmd = new SqlCommand(detailSql, con))
            {
                cmd.Parameters.AddWithValue("@HeaderId", headerId);
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                {
                    header.Lines.Add(new AccessoriesIssueLine
                    {
                        SourceDetailId = NullInt(rd["SourceDetailId"]),
                        RNumber = rd["RNumber"] as string,
                        ItemCode = rd["ItemCode"] as string,
                        ItemName = rd["ItemName"] as string,
                        UOM = rd["UOM"] as string,
                        ColorId = NullInt(rd["ColorId"]),
                        ColorName = rd["ColorName"] as string,
                        SizeId = NullInt(rd["SizeId"]),
                        SizeCode = rd["SizeCode"] as string,
                        Qty = Dec(rd["Qty"]),
                        UpdateQty = NullDec(rd["UpdateQty"]),
                        IssuQty = Dec(rd["IssuQty"]),
                        Remark = rd["Remark"] as string
                    });
                }
            }

            return header;
        }

        // --------------------------------------------------------------------
        // Production tab history: latest confirmed "Issuing to Production"
        // issues, most recent first, optionally narrowed by MRN Number
        // (contains-match, autosuggested from GetIssuedMrnNumbers below),
        // Factory (exact match - covers a wrong/missed MRN, where Factory is
        // still a reliable way to find the issue) and/or Issue Date range.
        // Capped at @top (the screen asks for 10) so it stays a quick
        // glance, not a full report.
        // --------------------------------------------------------------------
        public List<ProductionIssueHistoryItem> GetProductionIssueHistory(
            string mrnNumber, string factoryCode, DateTime? fromDate, DateTime? toDate, int top = 10)
        {
            var list = new List<ProductionIssueHistoryItem>();
            var sql = @"
                SELECT TOP (@top)
                    h.Id AS HeaderId, h.MRNNumber, h.FactoryCode, h.LineNumber,
                    h.PONumber, h.Style, h.MRColour, h.IssueDate, h.CreatedDate, h.CreatedBy,
                    COUNT(d.Id) AS RefCount,
                    ISNULL(SUM(d.IssuQty), 0) AS TotalIssueQty
                FROM AccessoriesIssuingHeaders h
                LEFT JOIN AccessoriesIssuingDetails d ON d.HeaderId = h.Id
                WHERE h.IssueType = 'Production'
                  AND (@MrnNumber IS NULL OR h.MRNNumber LIKE '%' + @MrnNumber + '%')
                  AND (@FactoryCode IS NULL OR h.FactoryCode = @FactoryCode)
                  AND (@FromDate IS NULL OR h.IssueDate >= @FromDate)
                  AND (@ToDate IS NULL OR h.IssueDate < @ToDateExclusive)
                GROUP BY h.Id, h.MRNNumber, h.FactoryCode, h.LineNumber,
                         h.PONumber, h.Style, h.MRColour, h.IssueDate, h.CreatedDate, h.CreatedBy
                ORDER BY h.CreatedDate DESC, h.Id DESC;";

            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@top", top);
            cmd.Parameters.AddWithValue("@MrnNumber",
                string.IsNullOrWhiteSpace(mrnNumber) ? (object)DBNull.Value : mrnNumber.Trim());
            cmd.Parameters.AddWithValue("@FactoryCode",
                string.IsNullOrWhiteSpace(factoryCode) ? (object)DBNull.Value : factoryCode.Trim());
            cmd.Parameters.AddWithValue("@FromDate", (object)fromDate?.Date ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ToDate", (object)toDate?.Date ?? DBNull.Value);
            // Date filter is inclusive of the whole "To" day, so it's compared
            // as "< the day after" rather than "<= ToDate" (which would only
            // match rows stored exactly at midnight).
            cmd.Parameters.AddWithValue("@ToDateExclusive", (object)toDate?.Date.AddDays(1) ?? DBNull.Value);

            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                list.Add(new ProductionIssueHistoryItem
                {
                    HeaderId = Convert.ToInt32(rd["HeaderId"]),
                    MRNNumber = rd["MRNNumber"] as string,
                    FactoryCode = rd["FactoryCode"] as string,
                    LineNo = rd["LineNumber"] as string,
                    PONumber = rd["PONumber"] as string,
                    Style = rd["Style"] as string,
                    Colour = rd["MRColour"] as string,
                    IssueDate = Convert.ToDateTime(rd["IssueDate"]),
                    CreatedDate = Convert.ToDateTime(rd["CreatedDate"]),
                    CreatedBy = rd["CreatedBy"] as string,
                    RefCount = Convert.ToInt32(rd["RefCount"]),
                    TotalIssueQty = Dec(rd["TotalIssueQty"])
                });
            }
            return list;
        }

        // --------------------------------------------------------------------
        // Inter Factory tab history: latest confirmed transfers, most recent
        // first, optionally narrowed by Issue No (the auto-generated number -
        // there's no MRN Number to search by instead), Factory (either From
        // or To) and/or Issue Date range. Capped at @top (the screen asks for
        // 10) so it stays a quick glance, not a full report.
        // --------------------------------------------------------------------
        public List<InterFactoryIssueHistoryItem> GetInterFactoryIssueHistory(
            string issueNo, string factoryCode, DateTime? fromDate, DateTime? toDate, int top = 10)
        {
            var list = new List<InterFactoryIssueHistoryItem>();
            var sql = @"
                SELECT TOP (@top)
                    h.Id AS HeaderId, h.IssueNumber, h.FactoryCode, h.ToFactoryCode,
                    h.PONumber, h.Style, h.MRColour, h.IssueDate, h.CreatedDate, h.CreatedBy,
                    COUNT(d.Id) AS RefCount,
                    ISNULL(SUM(d.IssuQty), 0) AS TotalIssueQty
                FROM AccessoriesIssuingHeaders h
                LEFT JOIN AccessoriesIssuingDetails d ON d.HeaderId = h.Id
                WHERE h.IssueType = 'InterFactory'
                  AND (@IssueNo IS NULL OR h.IssueNumber LIKE '%' + @IssueNo + '%')
                  AND (@FactoryCode IS NULL OR h.FactoryCode = @FactoryCode OR h.ToFactoryCode = @FactoryCode)
                  AND (@FromDate IS NULL OR h.IssueDate >= @FromDate)
                  AND (@ToDate IS NULL OR h.IssueDate < @ToDateExclusive)
                GROUP BY h.Id, h.IssueNumber, h.FactoryCode, h.ToFactoryCode,
                         h.PONumber, h.Style, h.MRColour, h.IssueDate, h.CreatedDate, h.CreatedBy
                ORDER BY h.CreatedDate DESC, h.Id DESC;";

            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@top", top);
            cmd.Parameters.AddWithValue("@IssueNo",
                string.IsNullOrWhiteSpace(issueNo) ? (object)DBNull.Value : issueNo.Trim());
            cmd.Parameters.AddWithValue("@FactoryCode",
                string.IsNullOrWhiteSpace(factoryCode) ? (object)DBNull.Value : factoryCode.Trim());
            cmd.Parameters.AddWithValue("@FromDate", (object)fromDate?.Date ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ToDate", (object)toDate?.Date ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ToDateExclusive", (object)toDate?.Date.AddDays(1) ?? DBNull.Value);

            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                list.Add(new InterFactoryIssueHistoryItem
                {
                    HeaderId = Convert.ToInt32(rd["HeaderId"]),
                    IssueNumber = rd["IssueNumber"] as string,
                    FactoryCode = rd["FactoryCode"] as string,
                    ToFactoryCode = rd["ToFactoryCode"] as string,
                    PONumber = rd["PONumber"] as string,
                    Style = rd["Style"] as string,
                    Colour = rd["MRColour"] as string,
                    IssueDate = Convert.ToDateTime(rd["IssueDate"]),
                    CreatedDate = Convert.ToDateTime(rd["CreatedDate"]),
                    CreatedBy = rd["CreatedBy"] as string,
                    RefCount = Convert.ToInt32(rd["RefCount"]),
                    TotalIssueQty = Dec(rd["TotalIssueQty"])
                });
            }
            return list;
        }

        // --------------------------------------------------------------------
        // MRN Number autosuggest: distinct MRN Numbers already used on a
        // confirmed Production issue, for the Production tab's history
        // filter's type-ahead. No search -> most recent 50 (page load, fills
        // the datalist). With search -> contains-match.
        // --------------------------------------------------------------------
        public List<string> GetIssuedMrnNumbers(string search = null)
        {
            var list = new List<string>();
            const string sql = @"
                SELECT DISTINCT TOP 50 h.MRNNumber
                FROM AccessoriesIssuingHeaders h
                WHERE h.MRNNumber IS NOT NULL
                  AND LTRIM(RTRIM(h.MRNNumber)) <> ''
                  AND (@search IS NULL OR h.MRNNumber LIKE '%' + @search + '%')
                ORDER BY h.MRNNumber;";

            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@search",
                string.IsNullOrWhiteSpace(search) ? (object)DBNull.Value : search.Trim());
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) list.Add(rd.GetString(0));
            return list;
        }

        // ====================================================================
        // Material Requirement and Allocation Chart excel import.
        // Reference data only: feeds the PO / Style / Colour dropdowns above.
        // Does not touch AccessoriesDetails or the R Number grid.
        // ====================================================================

        /// <summary>Creates the Material Requirement tables (and adds the
        /// Colour column to AccessoriesIssuingHeaders) the first time they're
        /// needed. Safe to call on every request - each check is a cheap
        /// catalog lookup and the DDL only runs once.</summary>
        public void EnsureSchema()
        {
            const string sql = @"
IF OBJECT_ID('dbo.MaterialRequirementMasters', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.MaterialRequirementMasters (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Buy NVARCHAR(50) NULL,
        PONumber NVARCHAR(50) NOT NULL,
        Style NVARCHAR(50) NOT NULL,
        GroupName NVARCHAR(200) NULL,
        Colour NVARCHAR(300) NOT NULL,
        CustomerPOQuantity DECIMAL(18,2) NULL,
        SourceFile NVARCHAR(255) NULL,
        CreatedBy NVARCHAR(100) NULL,
        CreatedDate DATETIME2 NOT NULL DEFAULT GETDATE(),
        CONSTRAINT UQ_MaterialRequirementMasters UNIQUE (PONumber, Style, Colour)
    );
END;

IF OBJECT_ID('dbo.MaterialRequirementDetails', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.MaterialRequirementDetails (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        MasterId INT NOT NULL,
        Component NVARCHAR(300) NULL,
        ItemCode NVARCHAR(100) NULL,
        ItemSize NVARCHAR(100) NULL,
        Size NVARCHAR(100) NULL,
        MaterialDescription NVARCHAR(1000) NULL,
        ItemColor NVARCHAR(200) NULL,
        Supplier NVARCHAR(300) NULL,
        UOM NVARCHAR(50) NULL,
        PRDYY NVARCHAR(100) NULL,
        Length DECIMAL(18,4) NULL,
        PairsSFY DECIMAL(18,4) NULL,
        OldYY DECIMAL(18,4) NULL,
        LostPercent DECIMAL(18,4) NULL,
        FinalConcordConsumption DECIMAL(18,4) NULL,
        Requirement DECIMAL(18,2) NULL,
        IssueQty DECIMAL(18,2) NULL,
        MRNNumber NVARCHAR(500) NULL,
        Remark NVARCHAR(1000) NULL,
        ToBeIssue DECIMAL(18,2) NULL,
        CONSTRAINT FK_MaterialRequirementDetails_Masters FOREIGN KEY (MasterId)
            REFERENCES dbo.MaterialRequirementMasters(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_MaterialRequirementDetails_MasterId ON dbo.MaterialRequirementDetails(MasterId);
END;

IF COL_LENGTH('dbo.AccessoriesIssuingHeaders', 'MRColour') IS NULL
BEGIN
    ALTER TABLE dbo.AccessoriesIssuingHeaders ADD MRColour NVARCHAR(300) NULL;
END;

-- Production Line entered on the Issuing to Production tab - saved so a
-- confirmed issue's dispatch note can be reprinted later with the same data.
-- Named LineNumber, not LineNo - LINENO is a reserved T-SQL keyword and
-- fails with Incorrect syntax near the keyword LineNo as a bare column name.
IF COL_LENGTH('dbo.AccessoriesIssuingHeaders', 'LineNumber') IS NULL
BEGIN
    ALTER TABLE dbo.AccessoriesIssuingHeaders ADD LineNumber NVARCHAR(50) NULL;
END;

-- InterFactory transfers have no MRN Number, so an Issue Number (e.g.
-- TRF-000123) is auto-generated at Confirm Issue instead - this is where
-- it's written back to and later searched/reprinted by.
IF COL_LENGTH('dbo.AccessoriesIssuingHeaders', 'IssueNumber') IS NULL
BEGIN
    ALTER TABLE dbo.AccessoriesIssuingHeaders ADD IssueNumber NVARCHAR(50) NULL;
END;

-- No. of Packages is free text (numbers, words, symbols), saved so a reprint
-- from history shows the same value.
IF COL_LENGTH('dbo.AccessoriesIssuingHeaders', 'NoOfPackages') IS NULL
BEGIN
    ALTER TABLE dbo.AccessoriesIssuingHeaders ADD NoOfPackages NVARCHAR(1000) NULL;
END
ELSE IF COL_LENGTH('dbo.AccessoriesIssuingHeaders', 'NoOfPackages') < 2000
BEGIN
    ALTER TABLE dbo.AccessoriesIssuingHeaders ALTER COLUMN NoOfPackages NVARCHAR(1000) NULL;
END;

-- A header can carry many comma-separated PO numbers (one per ref scanned),
-- which overflowed the original narrow column (String or binary data would
-- be truncated, column PONumber). Widen it if it is narrower than 1000.
IF COL_LENGTH('dbo.AccessoriesIssuingHeaders', 'PONumber') BETWEEN 1 AND 1999
BEGIN
    ALTER TABLE dbo.AccessoriesIssuingHeaders ALTER COLUMN PONumber NVARCHAR(1000) NULL;
END;

-- Per-row remark typed on the issue grid.
IF COL_LENGTH('dbo.AccessoriesIssuingDetails', 'Remark') IS NULL
BEGIN
    ALTER TABLE dbo.AccessoriesIssuingDetails ADD Remark NVARCHAR(500) NULL;
END;

-- One row per PO + Style pair on an issue (+ Add more on the screen);
-- printed as its own table on the downloaded note.
IF OBJECT_ID('dbo.AccessoriesIssuingPOStyles', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AccessoriesIssuingPOStyles (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        HeaderId INT NOT NULL,
        PONumber NVARCHAR(100) NULL,
        Style NVARCHAR(100) NULL,
        Colour NVARCHAR(300) NULL
    );
    CREATE INDEX IX_AccessoriesIssuingPOStyles_HeaderId ON dbo.AccessoriesIssuingPOStyles(HeaderId);
END;
IF COL_LENGTH('dbo.AccessoriesIssuingPOStyles', 'Colour') IS NULL
BEGIN
    ALTER TABLE dbo.AccessoriesIssuingPOStyles ADD Colour NVARCHAR(300) NULL;
END;

-- Widen columns that turned out too narrow for real data (e.g. MRN Number
-- cells that list several MRNs). Safe to re-run: growing an NVARCHAR is a
-- metadata-only change in SQL Server, so this is cheap even when already wide.
IF OBJECT_ID('dbo.MaterialRequirementMasters', 'U') IS NOT NULL
BEGIN
    IF COL_LENGTH('dbo.MaterialRequirementMasters', 'Colour') < 600
        ALTER TABLE dbo.MaterialRequirementMasters ALTER COLUMN Colour NVARCHAR(300) NOT NULL;
    IF COL_LENGTH('dbo.MaterialRequirementMasters', 'GroupName') < 400
        ALTER TABLE dbo.MaterialRequirementMasters ALTER COLUMN GroupName NVARCHAR(200) NULL;
END;

IF OBJECT_ID('dbo.MaterialRequirementDetails', 'U') IS NOT NULL
BEGIN
    IF COL_LENGTH('dbo.MaterialRequirementDetails', 'MRNNumber') < 1000
        ALTER TABLE dbo.MaterialRequirementDetails ALTER COLUMN MRNNumber NVARCHAR(500) NULL;
    IF COL_LENGTH('dbo.MaterialRequirementDetails', 'Remark') < 2000
        ALTER TABLE dbo.MaterialRequirementDetails ALTER COLUMN Remark NVARCHAR(1000) NULL;
    IF COL_LENGTH('dbo.MaterialRequirementDetails', 'MaterialDescription') < 2000
        ALTER TABLE dbo.MaterialRequirementDetails ALTER COLUMN MaterialDescription NVARCHAR(1000) NULL;
    IF COL_LENGTH('dbo.MaterialRequirementDetails', 'Component') < 600
        ALTER TABLE dbo.MaterialRequirementDetails ALTER COLUMN Component NVARCHAR(300) NULL;
    IF COL_LENGTH('dbo.MaterialRequirementDetails', 'Supplier') < 600
        ALTER TABLE dbo.MaterialRequirementDetails ALTER COLUMN Supplier NVARCHAR(300) NULL;
    IF COL_LENGTH('dbo.MaterialRequirementDetails', 'ItemColor') < 400
        ALTER TABLE dbo.MaterialRequirementDetails ALTER COLUMN ItemColor NVARCHAR(200) NULL;
    IF COL_LENGTH('dbo.MaterialRequirementDetails', 'ItemCode') < 200
        ALTER TABLE dbo.MaterialRequirementDetails ALTER COLUMN ItemCode NVARCHAR(100) NULL;
END;

-- Same Address/Telephone/Email columns FactoryController.EnsureFactoryContactColumns
-- adds to dbo.Factory - repeated here (idempotent) so this screen doesn't fail if it's
-- opened before Factory Management ever is.
IF COL_LENGTH('dbo.Factory', 'Address') IS NULL
BEGIN
    ALTER TABLE dbo.Factory ADD Address NVARCHAR(250) NULL;
END;

IF COL_LENGTH('dbo.Factory', 'Telephone') IS NULL
BEGIN
    ALTER TABLE dbo.Factory ADD Telephone NVARCHAR(50) NULL;
END;

IF COL_LENGTH('dbo.Factory', 'Email') IS NULL
BEGIN
    ALTER TABLE dbo.Factory ADD Email NVARCHAR(100) NULL;
END;

-- Excess(+) barcode labels printed from the Barcode Mismatch tab - one row per
-- printed/printable child barcode. Deliberately separate from
-- AccessoriesSplitHistory (Issuing > Split) even though the shape is nearly
-- identical, so the two screens' histories don't get mixed together.
IF OBJECT_ID('dbo.AccessoriesExcessHistory', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AccessoriesExcessHistory (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ParentRNumber NVARCHAR(50) NOT NULL,
        ChildRNumber NVARCHAR(50) NOT NULL,
        ItemCode NVARCHAR(50) NULL,
        ItemName NVARCHAR(200) NULL,
        ColorName NVARCHAR(100) NULL,
        SizeCode NVARCHAR(50) NULL,
        PONumber NVARCHAR(50) NULL,
        BatchNo NVARCHAR(50) NULL,
        ContainerNo NVARCHAR(50) NULL,
        UOM NVARCHAR(20) NULL,
        ExcessQty DECIMAL(18,2) NOT NULL,
        InvoiceNumber NVARCHAR(50) NULL,
        InvoiceDate NVARCHAR(20) NULL,
        ImpNo NVARCHAR(50) NULL,
        FactoryCode NVARCHAR(20) NULL,
        SupplierName NVARCHAR(200) NULL,
        BuyerName NVARCHAR(200) NULL,
        CreatedBy NVARCHAR(100) NULL,
        CreatedDate DATETIME2 NOT NULL DEFAULT GETDATE(),
        Printed BIT NOT NULL DEFAULT 0,
        PrintedOn DATETIME2 NULL,
        PrintedBy NVARCHAR(100) NULL
    );
    CREATE INDEX IX_AccessoriesExcessHistory_CreatedDate ON dbo.AccessoriesExcessHistory(CreatedDate DESC);
END;";

            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.ExecuteNonQuery();
        }

        // Defensive truncation: even after widening the columns above, cut
        // any value that still doesn't fit rather than let the insert throw.
        private static string Trunc(string s, int max) =>
            string.IsNullOrEmpty(s) || s.Length <= max ? s : s.Substring(0, max);

        // The columns every "Material Req"-shaped sheet must have for us to
        // recognise it. Everything else is read opportunistically.
        private static readonly string[] MrRequiredHeaders =
            { "PO NUMBER", "STYLE", "COLOR", "S MATERIAL", "SUPPLIER", "UOM" };

        private static string NormalizeHeader(string s) =>
            Regex.Replace(s ?? "", @"\s+", " ").Trim().ToUpperInvariant();

        private sealed class MrRow
        {
            public string Buy, PONumber, Style, GroupName, Colour;
            public decimal? CustomerPOQuantity;
            public string Component, ItemCode, ItemSize, Size, MaterialDescription, ItemColor, Supplier, UOM, PRDYY, MRNNumber, Remark;
            public decimal? Length, PairsSFY, OldYY, LostPercent, FinalConcordConsumption, Requirement, IssueQty, ToBeIssue;
        }

        /// <summary>Finds the header row (scanning the first few rows, since
        /// it isn't always row 1) and builds a normalized-header -> column map.
        /// Returns headerRow = -1 if this sheet isn't a Material Req sheet.</summary>
        private static (int headerRow, Dictionary<string, int> map) FindMrHeaderRow(ExcelWorksheet sheet)
        {
            int maxScan = Math.Min(10, sheet.Dimension?.End.Row ?? 0);
            for (int r = 1; r <= maxScan; r++)
            {
                var map = new Dictionary<string, int>();
                for (int c = 1; c <= sheet.Dimension.End.Column; c++)
                {
                    var h = NormalizeHeader(sheet.Cells[r, c].Text);
                    if (!string.IsNullOrEmpty(h) && !map.ContainsKey(h)) map[h] = c;
                }
                if (MrRequiredHeaders.All(map.ContainsKey))
                    return (r, map);
            }
            return (-1, null);
        }

        private static string Cell(ExcelWorksheet sheet, int row, Dictionary<string, int> map, string key)
        {
            if (!map.TryGetValue(key, out var col)) return null;
            var v = sheet.Cells[row, col].Text;
            return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        }

        private static decimal? ParseDec(string s) =>
            decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : (decimal?)null;

        /// <summary>
        /// Imports a "Material Requirement and Allocation Chart" excel.
        /// Scans every worksheet for one that has the Material Req column
        /// shape (sheet name and exact header row vary between Buy files),
        /// groups rows by PO+Style+Colour, and inserts only the PO/Style/Colour
        /// groups and material lines that aren't already in the database -
        /// re-uploading the same or an updated file only adds new records.
        /// </summary>
        public MaterialRequirementUploadResult UploadMaterialRequirement(Stream fileStream, string fileName, string uploadedBy)
        {
            EnsureSchema();
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            var rows = new List<MrRow>();
            int skippedInvalid = 0;

            using (var package = new ExcelPackage(fileStream))
            {
                foreach (var sheet in package.Workbook.Worksheets)
                {
                    if (sheet.Dimension == null) continue;

                    var (headerRow, map) = FindMrHeaderRow(sheet);
                    if (headerRow < 0) continue; // not a Material Req shaped sheet (e.g. Size Break Down)

                    for (int r = headerRow + 1; r <= sheet.Dimension.End.Row; r++)
                    {
                        var po = Cell(sheet, r, map, "PO NUMBER");
                        var style = Cell(sheet, r, map, "STYLE");
                        var colour = Cell(sheet, r, map, "COLOR");
                        var itemCode = Cell(sheet, r, map, "S MATERIAL");

                        if (po == null && style == null && colour == null && itemCode == null)
                            continue; // fully blank row, not worth counting as invalid

                        if (po == null || style == null || colour == null || itemCode == null)
                        {
                            skippedInvalid++;
                            continue;
                        }

                        rows.Add(new MrRow
                        {
                            Buy = Cell(sheet, r, map, "BUY"),
                            PONumber = po,
                            Style = style,
                            GroupName = Cell(sheet, r, map, "GROUP"),
                            Colour = colour,
                            CustomerPOQuantity = ParseDec(Cell(sheet, r, map, "CUSTOMER PO QUANTITY")),
                            Component = Cell(sheet, r, map, "COMPONETS") ?? Cell(sheet, r, map, "COMPONENTS"),
                            ItemCode = itemCode,
                            ItemSize = Cell(sheet, r, map, "ITEM SIZE"),
                            Size = Cell(sheet, r, map, "SIZE"),
                            MaterialDescription = Cell(sheet, r, map, "MATERIAL DESCRIPTION"),
                            ItemColor = Cell(sheet, r, map, "ITEM COLOR"),
                            Supplier = Cell(sheet, r, map, "SUPPLIER"),
                            UOM = Cell(sheet, r, map, "UOM"),
                            PRDYY = Cell(sheet, r, map, "PRD YY"),
                            Length = ParseDec(Cell(sheet, r, map, "LENGTH")),
                            PairsSFY = ParseDec(Cell(sheet, r, map, "PAIRS/SF/Y")),
                            OldYY = ParseDec(Cell(sheet, r, map, "OLD YY")),
                            LostPercent = ParseDec(Cell(sheet, r, map, "LOST%")),
                            FinalConcordConsumption = ParseDec(Cell(sheet, r, map, "FINAL CONCORD CONSUMPTION")),
                            Requirement = ParseDec(Cell(sheet, r, map, "REQUIREMENT")),
                            IssueQty = ParseDec(Cell(sheet, r, map, "ISSUE QTY")),
                            MRNNumber = Cell(sheet, r, map, "MRN NUMBER"),
                            Remark = Cell(sheet, r, map, "REMARK"),
                            ToBeIssue = ParseDec(Cell(sheet, r, map, "TO BE ISSUE"))
                        });
                    }
                }
            }

            if (rows.Count == 0)
            {
                return new MaterialRequirementUploadResult
                {
                    Success = false,
                    Message = "No Material Requirement rows found in this file. Expected columns like PO Number, Style, Color, S Material, Supplier, UOM.",
                    SkippedInvalidRows = skippedInvalid
                };
            }

            var groups = rows
                .GroupBy(r => (r.PONumber, r.Style, r.Colour))
                .ToList();

            using var con = Open();
            using var tx = con.BeginTransaction();
            try
            {
                // Preload existing master keys and existing detail keys so we
                // only insert what's genuinely new.
                var existingMasters = new Dictionary<(string, string, string), int>();
                using (var cmd = new SqlCommand(
                    "SELECT Id, PONumber, Style, Colour FROM MaterialRequirementMasters;", con, tx))
                using (var rd = cmd.ExecuteReader())
                {
                    while (rd.Read())
                        existingMasters[(rd.GetString(1).ToUpperInvariant(), rd.GetString(2).ToUpperInvariant(), rd.GetString(3).ToUpperInvariant())] = rd.GetInt32(0);
                }

                var existingDetailKeys = new HashSet<(int, string, string)>();
                using (var cmd = new SqlCommand(
                    "SELECT MasterId, ItemCode, Size FROM MaterialRequirementDetails;", con, tx))
                using (var rd = cmd.ExecuteReader())
                {
                    while (rd.Read())
                        existingDetailKeys.Add((rd.GetInt32(0), (rd.IsDBNull(1) ? "" : rd.GetString(1)).ToUpperInvariant(), (rd.IsDBNull(2) ? "" : rd.GetString(2)).ToUpperInvariant()));
                }

                int newGroups = 0, newDetailRows = 0, duplicateDetailRows = 0;

                const string insMaster = @"
                    INSERT INTO MaterialRequirementMasters
                        (Buy, PONumber, Style, GroupName, Colour, CustomerPOQuantity, SourceFile, CreatedBy, CreatedDate)
                    VALUES
                        (@Buy, @PONumber, @Style, @GroupName, @Colour, @CustomerPOQuantity, @SourceFile, @CreatedBy, GETDATE());
                    SELECT CAST(SCOPE_IDENTITY() AS int);";

                const string insDetail = @"
                    INSERT INTO MaterialRequirementDetails
                        (MasterId, Component, ItemCode, ItemSize, Size, MaterialDescription, ItemColor, Supplier, UOM,
                         PRDYY, Length, PairsSFY, OldYY, LostPercent, FinalConcordConsumption, Requirement, IssueQty,
                         MRNNumber, Remark, ToBeIssue)
                    VALUES
                        (@MasterId, @Component, @ItemCode, @ItemSize, @Size, @MaterialDescription, @ItemColor, @Supplier, @UOM,
                         @PRDYY, @Length, @PairsSFY, @OldYY, @LostPercent, @FinalConcordConsumption, @Requirement, @IssueQty,
                         @MRNNumber, @Remark, @ToBeIssue);";

                foreach (var group in groups)
                {
                    var first = group.First();
                    var masterKey = (group.Key.PONumber.ToUpperInvariant(), group.Key.Style.ToUpperInvariant(), group.Key.Colour.ToUpperInvariant());

                    if (!existingMasters.TryGetValue(masterKey, out var masterId))
                    {
                        using var cmd = new SqlCommand(insMaster, con, tx);
                        cmd.Parameters.AddWithValue("@Buy", (object)Trunc(first.Buy, 50) ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@PONumber", Trunc(first.PONumber, 50));
                        cmd.Parameters.AddWithValue("@Style", Trunc(first.Style, 50));
                        cmd.Parameters.AddWithValue("@GroupName", (object)Trunc(first.GroupName, 200) ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Colour", Trunc(first.Colour, 300));
                        cmd.Parameters.AddWithValue("@CustomerPOQuantity", (object)first.CustomerPOQuantity ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@SourceFile", (object)Trunc(fileName, 255) ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@CreatedBy", (object)Trunc(uploadedBy, 100) ?? DBNull.Value);
                        masterId = (int)cmd.ExecuteScalar();

                        existingMasters[masterKey] = masterId;
                        newGroups++;
                    }

                    foreach (var row in group)
                    {
                        var detailKey = (masterId, (row.ItemCode ?? "").ToUpperInvariant(), (row.Size ?? "").ToUpperInvariant());
                        if (!existingDetailKeys.Add(detailKey))
                        {
                            duplicateDetailRows++;
                            continue;
                        }

                        using var cmd = new SqlCommand(insDetail, con, tx);
                        cmd.Parameters.AddWithValue("@MasterId", masterId);
                        cmd.Parameters.AddWithValue("@Component", (object)Trunc(row.Component, 300) ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@ItemCode", (object)Trunc(row.ItemCode, 100) ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@ItemSize", (object)Trunc(row.ItemSize, 100) ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Size", (object)Trunc(row.Size, 100) ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@MaterialDescription", (object)Trunc(row.MaterialDescription, 1000) ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@ItemColor", (object)Trunc(row.ItemColor, 200) ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Supplier", (object)Trunc(row.Supplier, 300) ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@UOM", (object)Trunc(row.UOM, 50) ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@PRDYY", (object)Trunc(row.PRDYY, 100) ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Length", (object)row.Length ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@PairsSFY", (object)row.PairsSFY ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@OldYY", (object)row.OldYY ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@LostPercent", (object)row.LostPercent ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@FinalConcordConsumption", (object)row.FinalConcordConsumption ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Requirement", (object)row.Requirement ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@IssueQty", (object)row.IssueQty ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@MRNNumber", (object)Trunc(row.MRNNumber, 500) ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Remark", (object)Trunc(row.Remark, 1000) ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@ToBeIssue", (object)row.ToBeIssue ?? DBNull.Value);
                        cmd.ExecuteNonQuery();
                        newDetailRows++;
                    }
                }

                tx.Commit();

                var message = newGroups == 0 && newDetailRows == 0
                    ? $"Nothing new - all {duplicateDetailRows} rows already exist for these PO/Style/Colour combinations."
                    : $"Imported {newGroups} new PO/Style/Colour group(s) and {newDetailRows} new material line(s)." +
                      (duplicateDetailRows > 0 ? $" Skipped {duplicateDetailRows} already-existing line(s)." : "") +
                      (skippedInvalid > 0 ? $" Skipped {skippedInvalid} row(s) missing PO/Style/Colour/Item Code." : "");

                return new MaterialRequirementUploadResult
                {
                    Success = true,
                    Message = message,
                    NewGroups = newGroups,
                    NewDetailRows = newDetailRows,
                    DuplicateDetailRows = duplicateDetailRows,
                    SkippedInvalidRows = skippedInvalid
                };
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }
    }
}