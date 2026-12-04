using System;
using System.IO;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using StoresManagementSystem.Data;

namespace StoresManagementSystem.Controllers
{
    [Authorize]
    public class AccessoriesReconciliationController : Controller
    {
        private readonly AccessoriesReconciliationRepository _repo;

        public AccessoriesReconciliationController(IConfiguration config)
        {
            _repo = new AccessoriesReconciliationRepository(config);
        }

        public IActionResult Index()
        {
            _repo.EnsureSchema();
            return View();
        }

        public IActionResult AddReconciliation()
        {
            _repo.EnsureSchema();
            return View();
        }

        [HttpPost]
        public IActionResult UploadBOM(IFormFile excelFile)
        {
            if (excelFile == null || excelFile.Length == 0)
                return Json(new { success = false, message = "Please select a file to upload." });

            var ext = Path.GetExtension(excelFile.FileName).ToLowerInvariant();
            if (ext != ".xlsx" && ext != ".xls")
                return Json(new { success = false, message = "Please upload an Excel file (.xlsx or .xls)." });

            try
            {
                using var stream = new MemoryStream();
                excelFile.CopyTo(stream);
                stream.Position = 0;

                var currentUser = User.Identity?.Name ?? "System";
                var result = _repo.UploadBOM(stream, excelFile.FileName, currentUser);
                return Json(new { success = result.Success, message = result.Message });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error processing file: " + ex.Message });
            }
        }

        [HttpGet]
        public IActionResult GetBOMStyles()
        {
            var styles = _repo.GetBOMStyles();
            return Json(new { success = true, data = styles });
        }

        [HttpGet]
        public IActionResult GetReconciliationPreview(string style)
        {
            if (string.IsNullOrWhiteSpace(style))
                return Json(new { success = false, message = "Style is required." });

            var lines = _repo.GetReconciliationPreview(style);
            if (lines.Count == 0)
                return Json(new { success = false, message = $"No BOM uploaded yet for style: {style}" });

            return Json(new { success = true, data = lines });
        }

        public class SaveReconciliationRequest
        {
            public string Style { get; set; }
            public string Remarks { get; set; }
        }

        [HttpPost]
        public IActionResult SaveReconciliation([FromBody] SaveReconciliationRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Style))
                return Json(new { success = false, message = "Style is required." });

            try
            {
                var currentUser = User.Identity?.Name ?? "System";
                var lines = _repo.GetReconciliationPreview(request.Style);
                if (lines.Count == 0)
                    return Json(new { success = false, message = $"No BOM uploaded yet for style: {request.Style}" });

                _repo.SaveReconciliation(request.Style, request.Remarks, currentUser);
                return Json(new { success = true, message = $"Reconciliation saved for style {request.Style} ({lines.Count} item(s))." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error saving reconciliation: " + ex.Message });
            }
        }

        // style is optional - omit it to list saved reconciliations for every style.
        [HttpGet]
        public IActionResult GetReconciliationHistory(string style)
        {
            var history = _repo.GetReconciliationHistory(style);
            return Json(new { success = true, data = history });
        }

        [HttpGet]
        public IActionResult GetReconciliationDetails(int id)
        {
            var result = _repo.GetReconciliationDetails(id);
            if (!result.Found)
                return Json(new { success = false, message = "Reconciliation not found." });

            return Json(new
            {
                success = true,
                header = new { result.Id, result.Style, result.Remarks, result.CreatedBy, result.CreatedDate },
                data = result.Lines
            });
        }
    }
}
