using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using OfficeOpenXml;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace StoresManagementSystem.Data
{
    public class AccessoriesReconciliationLine
    {
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public string UOM { get; set; }
        public decimal RequiredQty { get; set; }
        public decimal IssuedQty { get; set; }
        public decimal VarianceQty { get; set; }
    }

    public class AccessoriesReconciliationHistoryItem
    {
        public int Id { get; set; }
        public string Style { get; set; }
        public string Remarks { get; set; }
        public string CreatedBy { get; set; }
        public string CreatedDate { get; set; }
        public int ItemCount { get; set; }
    }

    public class AccessoriesReconciliationDetailsResult
    {
        public bool Found { get; set; }
        public int Id { get; set; }
        public string Style { get; set; }
        public string Remarks { get; set; }
        public string CreatedBy { get; set; }
        public string CreatedDate { get; set; }
        public List<AccessoriesReconciliationLine> Lines { get; set; } = new();
    }

    public class AccessoriesBomUploadResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
    }

    public class AccessoriesReconciliationRepository
    {
        private readonly string _cs;

        public AccessoriesReconciliationRepository(IConfiguration config)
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
        // Schema - created on first use, same pattern as the rest of the
        // Accessories* repositories (no EF migrations in this project).
        // --------------------------------------------------------------------
        public void EnsureSchema()
        {
            const string sql = @"
IF OBJECT_ID('dbo.AccessoriesBOMItems', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AccessoriesBOMItems (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Style NVARCHAR(50) NOT NULL,
        ItemCode NVARCHAR(50) NOT NULL,
        ItemName NVARCHAR(200) NULL,
        UOM NVARCHAR(50) NULL,
        RequiredQty DECIMAL(18,2) NOT NULL DEFAULT 0,
        SourceFile NVARCHAR(255) NULL,
        CreatedBy NVARCHAR(100) NULL,
        CreatedDate DATETIME2 NOT NULL DEFAULT GETDATE(),
        ModifiedBy NVARCHAR(100) NULL,
        ModifiedDate DATETIME2 NULL,
        CONSTRAINT UQ_AccessoriesBOMItems_StyleItem UNIQUE (Style, ItemCode)
    );
END;

IF OBJECT_ID('dbo.AccessoriesReconciliations', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AccessoriesReconciliations (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Style NVARCHAR(50) NOT NULL,
        Remarks NVARCHAR(500) NULL,
        CreatedBy NVARCHAR(100) NULL,
        CreatedDate DATETIME2 NOT NULL DEFAULT GETDATE()
    );
END;

IF OBJECT_ID('dbo.AccessoriesReconciliationDetails', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AccessoriesReconciliationDetails (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ReconciliationId INT NOT NULL,
        ItemCode NVARCHAR(50) NOT NULL,
        ItemName NVARCHAR(200) NULL,
        UOM NVARCHAR(50) NULL,
        RequiredQty DECIMAL(18,2) NOT NULL DEFAULT 0,
        IssuedQty DECIMAL(18,2) NOT NULL DEFAULT 0,
        VarianceQty DECIMAL(18,2) NOT NULL DEFAULT 0,
        CONSTRAINT FK_AccessoriesReconciliationDetails_Header FOREIGN KEY (ReconciliationId)
            REFERENCES dbo.AccessoriesReconciliations(Id) ON DELETE CASCADE
    );
END;";

            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.ExecuteNonQuery();
        }

        private static decimal Dec(object v) => v == DBNull.Value || v == null ? 0m : Convert.ToDecimal(v);

        // --------------------------------------------------------------------
        // Upload BOM  (Style, Item Code, Item Name, UOM, Required Qty)
        // --------------------------------------------------------------------
        public AccessoriesBomUploadResult UploadBOM(Stream fileStream, string fileName, string uploadedBy)
        {
            EnsureSchema();
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            var rows = new List<(string Style, string ItemCode, string ItemName, string UOM, decimal RequiredQty)>();

            using (var package = new ExcelPackage(fileStream))
            {
                var sheet = package.Workbook.Worksheets.FirstOrDefault(s => s.Dimension != null);
                if (sheet == null)
                    return new AccessoriesBomUploadResult { Success = false, Message = "The uploaded file has no data." };

                var columnMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int col = 1; col <= sheet.Dimension.End.Column; col++)
                {
                    var header = sheet.Cells[1, col].Text?.Trim();
                    if (!string.IsNullOrEmpty(header)) columnMap[header] = col;
                }

                if (!columnMap.ContainsKey("Style") || !columnMap.ContainsKey("Item Code") || !columnMap.ContainsKey("Required Qty"))
                {
                    return new AccessoriesBomUploadResult
                    {
                        Success = false,
                        Message = "Excel must contain at least the columns: Style, Item Code, Required Qty (Item Name and UOM are optional)."
                    };
                }

                for (int row = 2; row <= sheet.Dimension.End.Row; row++)
                {
                    var style = sheet.Cells[row, columnMap["Style"]].Text?.Trim();
                    var itemCode = sheet.Cells[row, columnMap["Item Code"]].Text?.Trim();
                    if (string.IsNullOrWhiteSpace(style) || string.IsNullOrWhiteSpace(itemCode)) continue;

                    var itemName = columnMap.ContainsKey("Item Name") ? sheet.Cells[row, columnMap["Item Name"]].Text?.Trim() : null;
                    var uom = columnMap.ContainsKey("UOM") ? sheet.Cells[row, columnMap["UOM"]].Text?.Trim() : null;
                    var qtyText = sheet.Cells[row, columnMap["Required Qty"]].Text?.Trim();

                    if (!decimal.TryParse(qtyText, out var requiredQty)) continue;

                    rows.Add((style, itemCode, itemName, uom, requiredQty));
                }
            }

            if (rows.Count == 0)
                return new AccessoriesBomUploadResult { Success = false, Message = "No valid BOM rows found in the Excel file." };

            int inserted = 0, updated = 0;
            using var con = Open();
            using var tx = con.BeginTransaction();
            try
            {
                foreach (var r in rows)
                {
                    bool existedBefore;
                    using (var checkCmd = new SqlCommand(
                        "SELECT COUNT(*) FROM dbo.AccessoriesBOMItems WHERE Style = @Style AND ItemCode = @ItemCode;", con, tx))
                    {
                        checkCmd.Parameters.AddWithValue("@Style", r.Style);
                        checkCmd.Parameters.AddWithValue("@ItemCode", r.ItemCode);
                        existedBefore = Convert.ToInt32(checkCmd.ExecuteScalar()) > 0;
                    }

                    using var cmd = new SqlCommand(@"
IF EXISTS (SELECT 1 FROM dbo.AccessoriesBOMItems WHERE Style = @Style AND ItemCode = @ItemCode)
    UPDATE dbo.AccessoriesBOMItems
       SET RequiredQty = @RequiredQty, ItemName = @ItemName, UOM = @UOM,
           ModifiedBy = @User, ModifiedDate = GETDATE()
     WHERE Style = @Style AND ItemCode = @ItemCode;
ELSE
    INSERT INTO dbo.AccessoriesBOMItems (Style, ItemCode, ItemName, UOM, RequiredQty, SourceFile, CreatedBy, CreatedDate)
    VALUES (@Style, @ItemCode, @ItemName, @UOM, @RequiredQty, @SourceFile, @User, GETDATE());", con, tx);

                    cmd.Parameters.AddWithValue("@Style", r.Style);
                    cmd.Parameters.AddWithValue("@ItemCode", r.ItemCode);
                    cmd.Parameters.AddWithValue("@ItemName", (object)r.ItemName ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@UOM", (object)r.UOM ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@RequiredQty", r.RequiredQty);
                    cmd.Parameters.AddWithValue("@SourceFile", fileName);
                    cmd.Parameters.AddWithValue("@User", (object)uploadedBy ?? DBNull.Value);
                    cmd.ExecuteNonQuery();

                    if (existedBefore) updated++; else inserted++;
                }

                tx.Commit();
            }
            catch
            {
                tx.Rollback();
                throw;
            }

            return new AccessoriesBomUploadResult
            {
                Success = true,
                Message = $"BOM upload complete: {inserted} item(s) added, {updated} item(s) updated across {rows.Select(r => r.Style).Distinct().Count()} style(s)."
            };
        }

        // --------------------------------------------------------------------
        // Add Reconciliation  (BOM Required Qty vs Issued Qty, per Style)
        // --------------------------------------------------------------------
        public List<string> GetBOMStyles()
        {
            EnsureSchema();
            var list = new List<string>();
            using var con = Open();
            using var cmd = new SqlCommand("SELECT DISTINCT Style FROM dbo.AccessoriesBOMItems ORDER BY Style;", con);
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) list.Add(rd.GetString(0));
            return list;
        }

        private List<(string ItemCode, string ItemName, string UOM, decimal RequiredQty)> GetBOMItems(SqlConnection con, string style)
        {
            var list = new List<(string, string, string, decimal)>();
            using var cmd = new SqlCommand(
                "SELECT ItemCode, ItemName, UOM, RequiredQty FROM dbo.AccessoriesBOMItems WHERE Style = @Style ORDER BY ItemCode;", con);
            cmd.Parameters.AddWithValue("@Style", style);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
                list.Add((rd.GetString(0), rd.IsDBNull(1) ? null : rd.GetString(1), rd.IsDBNull(2) ? null : rd.GetString(2), rd.GetDecimal(3)));
            return list;
        }

        // Issued Qty per Item Code for a given Style, pulled from the real
        // Accessories Issuing tables (AccessoriesIssuingHeaders.Style joined
        // to AccessoriesIssuingDetails.IssuQty) - unlike Fabric, Accessories
        // issuing does carry the Style, so this figure is style-accurate.
        private Dictionary<string, decimal> GetIssuedQtyByStyle(SqlConnection con, string style, List<string> itemCodes)
        {
            var result = new Dictionary<string, decimal>();
            if (itemCodes == null || itemCodes.Count == 0) return result;

            const string sql = @"
SELECT d.ItemCode, SUM(d.IssuQty) AS Issued
FROM AccessoriesIssuingDetails d
JOIN AccessoriesIssuingHeaders h ON h.Id = d.HeaderId
WHERE h.Style = @Style AND d.ItemCode IN (SELECT value FROM STRING_SPLIT(@ItemCodes, ','))
GROUP BY d.ItemCode;";

            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Style", style);
            cmd.Parameters.AddWithValue("@ItemCodes", string.Join(",", itemCodes));
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) result[rd.GetString(0)] = Dec(rd["Issued"]);
            return result;
        }

        public List<AccessoriesReconciliationLine> GetReconciliationPreview(string style)
        {
            EnsureSchema();
            using var con = Open();
            var bomItems = GetBOMItems(con, style);
            var issued = GetIssuedQtyByStyle(con, style, bomItems.Select(b => b.ItemCode).ToList());

            return bomItems.Select(b =>
            {
                var issuedQty = issued.TryGetValue(b.ItemCode, out var q) ? q : 0m;
                return new AccessoriesReconciliationLine
                {
                    ItemCode = b.ItemCode,
                    ItemName = b.ItemName,
                    UOM = b.UOM,
                    RequiredQty = b.RequiredQty,
                    IssuedQty = issuedQty,
                    VarianceQty = issuedQty - b.RequiredQty
                };
            }).ToList();
        }

        public int SaveReconciliation(string style, string remarks, string createdBy)
        {
            EnsureSchema();
            using var con = Open();
            var bomItems = GetBOMItems(con, style);
            var issued = GetIssuedQtyByStyle(con, style, bomItems.Select(b => b.ItemCode).ToList());

            using var tx = con.BeginTransaction();
            try
            {
                int reconId;
                using (var cmd = new SqlCommand(@"
INSERT INTO dbo.AccessoriesReconciliations (Style, Remarks, CreatedBy, CreatedDate)
VALUES (@Style, @Remarks, @User, GETDATE());
SELECT CAST(SCOPE_IDENTITY() AS int);", con, tx))
                {
                    cmd.Parameters.AddWithValue("@Style", style);
                    cmd.Parameters.AddWithValue("@Remarks", (object)remarks ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@User", (object)createdBy ?? DBNull.Value);
                    reconId = Convert.ToInt32(cmd.ExecuteScalar());
                }

                foreach (var b in bomItems)
                {
                    var issuedQty = issued.TryGetValue(b.ItemCode, out var q) ? q : 0m;
                    using var cmd = new SqlCommand(@"
INSERT INTO dbo.AccessoriesReconciliationDetails (ReconciliationId, ItemCode, ItemName, UOM, RequiredQty, IssuedQty, VarianceQty)
VALUES (@ReconId, @ItemCode, @ItemName, @UOM, @RequiredQty, @IssuedQty, @VarianceQty);", con, tx);
                    cmd.Parameters.AddWithValue("@ReconId", reconId);
                    cmd.Parameters.AddWithValue("@ItemCode", b.ItemCode);
                    cmd.Parameters.AddWithValue("@ItemName", (object)b.ItemName ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@UOM", (object)b.UOM ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@RequiredQty", b.RequiredQty);
                    cmd.Parameters.AddWithValue("@IssuedQty", issuedQty);
                    cmd.Parameters.AddWithValue("@VarianceQty", issuedQty - b.RequiredQty);
                    cmd.ExecuteNonQuery();
                }

                tx.Commit();
                return reconId;
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }

        // style is optional - null/blank returns saved reconciliations for
        // every style, which is what the "View Reconciliation" tab shows by default.
        public List<AccessoriesReconciliationHistoryItem> GetReconciliationHistory(string style)
        {
            EnsureSchema();
            var list = new List<AccessoriesReconciliationHistoryItem>();
            using var con = Open();
            using var cmd = new SqlCommand(@"
SELECT h.Id, h.Style, h.Remarks, h.CreatedBy, h.CreatedDate,
       (SELECT COUNT(*) FROM dbo.AccessoriesReconciliationDetails d WHERE d.ReconciliationId = h.Id) AS ItemCount
FROM dbo.AccessoriesReconciliations h
WHERE (@Style IS NULL OR h.Style = @Style)
ORDER BY h.CreatedDate DESC;", con);
            cmd.Parameters.AddWithValue("@Style", (object)(string.IsNullOrWhiteSpace(style) ? null : style) ?? DBNull.Value);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                list.Add(new AccessoriesReconciliationHistoryItem
                {
                    Id = rd.GetInt32(0),
                    Style = rd.GetString(1),
                    Remarks = rd.IsDBNull(2) ? null : rd.GetString(2),
                    CreatedBy = rd.IsDBNull(3) ? null : rd.GetString(3),
                    CreatedDate = rd.GetDateTime(4).ToString("dd-MMM-yyyy HH:mm"),
                    ItemCount = rd.GetInt32(5)
                });
            }
            return list;
        }

        public AccessoriesReconciliationDetailsResult GetReconciliationDetails(int id)
        {
            EnsureSchema();
            using var con = Open();

            var result = new AccessoriesReconciliationDetailsResult { Found = false };

            using (var cmd = new SqlCommand(
                "SELECT Id, Style, Remarks, CreatedBy, CreatedDate FROM dbo.AccessoriesReconciliations WHERE Id = @Id;", con))
            {
                cmd.Parameters.AddWithValue("@Id", id);
                using var rd = cmd.ExecuteReader();
                if (rd.Read())
                {
                    result.Found = true;
                    result.Id = rd.GetInt32(0);
                    result.Style = rd.GetString(1);
                    result.Remarks = rd.IsDBNull(2) ? null : rd.GetString(2);
                    result.CreatedBy = rd.IsDBNull(3) ? null : rd.GetString(3);
                    result.CreatedDate = rd.GetDateTime(4).ToString("dd-MMM-yyyy HH:mm");
                }
            }

            if (!result.Found) return result;

            using (var cmd = new SqlCommand(
                "SELECT ItemCode, ItemName, UOM, RequiredQty, IssuedQty, VarianceQty FROM dbo.AccessoriesReconciliationDetails WHERE ReconciliationId = @Id ORDER BY ItemCode;", con))
            {
                cmd.Parameters.AddWithValue("@Id", id);
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                {
                    result.Lines.Add(new AccessoriesReconciliationLine
                    {
                        ItemCode = rd.GetString(0),
                        ItemName = rd.IsDBNull(1) ? null : rd.GetString(1),
                        UOM = rd.IsDBNull(2) ? null : rd.GetString(2),
                        RequiredQty = rd.GetDecimal(3),
                        IssuedQty = rd.GetDecimal(4),
                        VarianceQty = rd.GetDecimal(5)
                    });
                }
            }

            return result;
        }
    }
}
