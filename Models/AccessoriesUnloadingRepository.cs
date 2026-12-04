using System;
using System.Collections.Generic;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using StoresManagementSystem.Models.AccessoriesUnloading;

namespace StoresManagementSystem.Data
{
    public class AccessoriesUnloadingRepository
    {
        private readonly string _cs;

        public AccessoriesUnloadingRepository(IConfiguration config)
        {
            _cs = config.GetConnectionString("DefaultConnection");
        }

        private SqlConnection Open()
        {
            var con = new SqlConnection(_cs);
            con.Open();
            return con;
        }

        // Validate an R Number (SequenceNumber) against AccessoriesDetails.
        public ItemStatusResult CheckItemStatus(string sequenceNumber)
        {
            const string sql = @"
                SELECT TOP 1 d.Id, d.ItemCode, d.ItemName, d.LocationRefNo
                FROM AccessoriesDetails d
                WHERE d.SequenceNumber = @seq;";

            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@seq", (object)sequenceNumber ?? DBNull.Value);
            using var rd = cmd.ExecuteReader();

            if (!rd.Read())
                return new ItemStatusResult { Success = true, CanProcess = false, Message = $"R Number '{sequenceNumber}' not found." };

            var loc = rd["LocationRefNo"] as string;
            return new ItemStatusResult
            {
                Success = true,
                CanProcess = true,
                CurrentLocation = loc,
                Message = string.IsNullOrWhiteSpace(loc)
                    ? "OK"
                    : $"Already stored at {loc} — saving will move it."
            };
        }

        // Validate a scanned/typed Location against the Location table.
        // Matches on SequenceNumber, which is what the Location dropdowns generate too.
        public LocationCheckResult CheckLocation(string sequenceNumber)
        {
            const string sql = @"
                SELECT TOP 1 SequenceNumber
                FROM Location
                WHERE SequenceNumber = @seq;";

            using var con = Open();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@seq", (object)sequenceNumber ?? DBNull.Value);
            using var rd = cmd.ExecuteReader();

            if (!rd.Read())
                return new LocationCheckResult { Success = true, Exists = false, Message = $"Location '{sequenceNumber}' not found." };

            return new LocationCheckResult { Success = true, Exists = true, Message = "OK" };
        }

        // Save storing: set LocationRefNo on each matching AccessoriesDetails
        // row. No separate header/detail log tables — AccessoriesDetails is
        // updated in place. Returns number of rows updated.
        public int BulkStore(StoringSubmitModel model, string createdBy)
        {
            using var con = Open();
            using var tx = con.BeginTransaction();
            try
            {
                const string updDetail = @"
                    UPDATE AccessoriesDetails SET LocationRefNo = @Location, ModifiedBy = @ModifiedBy, LastUpdated = GETDATE() WHERE SequenceNumber = @Ref;";

                int stored = 0;
                foreach (var p in model.LocationRefNoPairs)
                {
                    if (string.IsNullOrWhiteSpace(p.ReferenceNumber) || string.IsNullOrWhiteSpace(p.Location))
                        continue;

                    using var upd = new SqlCommand(updDetail, con, tx);
                    upd.Parameters.AddWithValue("@Location", p.Location);
                    upd.Parameters.AddWithValue("@Ref", p.ReferenceNumber);
                    upd.Parameters.AddWithValue("@ModifiedBy", (object)createdBy ?? DBNull.Value);
                    var rows = upd.ExecuteNonQuery();
                    stored += rows;

                    // Log the storing in the same Unloading table the location
                    // moves use (RollStatus "AccStored"), for the Barcodewise Log.
                    if (rows > 0)
                    {
                        using var log = new SqlCommand(@"
                            INSERT INTO Unloading (Location, ReferenceNumber, RollStatus, ScannedAt, Comment, IsStored, IsSelected, CreatedAt, CreatedBy)
                            VALUES (@Location, @Ref, 'AccStored', GETDATE(), 'Accessories stored (Arriving)', 1, 0, GETDATE(), @By);", con, tx);
                        log.Parameters.AddWithValue("@Location", p.Location);
                        log.Parameters.AddWithValue("@Ref", p.ReferenceNumber);
                        log.Parameters.AddWithValue("@By", (object)createdBy ?? DBNull.Value);
                        log.ExecuteNonQuery();
                    }
                }

                tx.Commit();
                return stored;
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }
    }
}