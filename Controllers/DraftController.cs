using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace StoresManagementSystem.Controllers
{
    // Pause / Resume for the Issuing and Split screens (wwwroot/js/paused-work.js).
    // The screen's in-progress state is stored as JSON in ScreenDrafts, per user
    // and screen, so the work survives lunch breaks, logouts and browser restarts.
    // Nothing is posted to inventory until the user resumes and submits as normal.
    [Authorize]
    public class DraftController : Controller
    {
        private readonly string _cs;

        public DraftController(IConfiguration config)
        {
            _cs = config.GetConnectionString("DefaultConnection");
        }

        private string CurrentUser => User.Identity?.Name ?? "System";

        [HttpGet]
        public IActionResult List(string screen)
        {
            var rows = new List<object>();
            using var con = new SqlConnection(_cs);
            con.Open();
            using var cmd = new SqlCommand(
                "SELECT Id, Title, PausedOn FROM ScreenDrafts WHERE UserName=@u AND ScreenKey=@s ORDER BY PausedOn DESC", con);
            cmd.Parameters.AddWithValue("@u", CurrentUser);
            cmd.Parameters.AddWithValue("@s", screen ?? "");
            using var r = cmd.ExecuteReader();
            while (r.Read())
                rows.Add(new { id = r.GetInt32(0), title = r.IsDBNull(1) ? "" : r.GetString(1), pausedOn = r.GetDateTime(2).ToString("dd-MMM-yyyy HH:mm") });
            return Json(new { success = true, data = rows });
        }

        [HttpGet]
        public IActionResult Get(int id)
        {
            using var con = new SqlConnection(_cs);
            con.Open();
            using var cmd = new SqlCommand("SELECT Payload FROM ScreenDrafts WHERE Id=@i AND UserName=@u", con);
            cmd.Parameters.AddWithValue("@i", id);
            cmd.Parameters.AddWithValue("@u", CurrentUser);
            var payload = cmd.ExecuteScalar() as string;
            if (payload == null) return Json(new { success = false, message = "Paused work not found." });
            return Json(new { success = true, payload });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Save(string screen, string title, string payload, bool replace = false)
        {
            if (string.IsNullOrWhiteSpace(screen) || string.IsNullOrWhiteSpace(payload))
                return Json(new { success = false, message = "Nothing to pause." });
            using var con = new SqlConnection(_cs);
            con.Open();
            // Auto-save keeps just one row per user + screen ("<screen>~auto").
            if (replace)
            {
                using var del = new SqlCommand("DELETE FROM ScreenDrafts WHERE UserName=@u AND ScreenKey=@s", con);
                del.Parameters.AddWithValue("@u", CurrentUser);
                del.Parameters.AddWithValue("@s", screen);
                del.ExecuteNonQuery();
            }
            using var cmd = new SqlCommand(
                "INSERT INTO ScreenDrafts (UserName, ScreenKey, Title, Payload, PausedOn) VALUES (@u,@s,@t,@p,@d)", con);
            cmd.Parameters.AddWithValue("@u", CurrentUser);
            cmd.Parameters.AddWithValue("@s", screen);
            cmd.Parameters.AddWithValue("@t", (object)(title ?? "") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p", payload);
            cmd.Parameters.AddWithValue("@d", DateTime.Now);
            cmd.ExecuteNonQuery();
            return Json(new { success = true });
        }

        // Removes a paused item - used both when it is resumed (it is back on the
        // screen) and when the user discards it.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Delete(int id)
        {
            using var con = new SqlConnection(_cs);
            con.Open();
            using var cmd = new SqlCommand("DELETE FROM ScreenDrafts WHERE Id=@i AND UserName=@u", con);
            cmd.Parameters.AddWithValue("@i", id);
            cmd.Parameters.AddWithValue("@u", CurrentUser);
            cmd.ExecuteNonQuery();
            return Json(new { success = true });
        }
    }
}
