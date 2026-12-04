using System;
using System.Linq;
using System.Reflection.Metadata.Ecma335;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models.AccessoriesUnloading;

namespace StoresManagementSystem.Controllers
{
    public class AccessoriesUnloadingController : Controller
    {
        private readonly AccessoriesUnloadingRepository _repo;

        // No DI registration needed.
        public AccessoriesUnloadingController(IConfiguration config)
        {
            _repo = new AccessoriesUnloadingRepository(config);
        }

        public IActionResult Index()
        {
            return View();
        }

        [HttpGet]
        public IActionResult CheckItemStatus(string sequenceNumber)
        {
            if (string.IsNullOrWhiteSpace(sequenceNumber))
                return Json(new ItemStatusResult { Success = false, CanProcess = false, Message = "Enter or scan an R Number." });
            
            try
            {
                return Json(_repo.CheckItemStatus(sequenceNumber.Trim()));

            }
            catch (Exception ex)
            {
                return Json(new ItemStatusResult { Success = false, CanProcess = false, Message = "Lookup failed: " + ex.Message });
            }
        }

        [HttpGet]
        public IActionResult CheckLocation(string sequenceNumber)
        {
            if (string.IsNullOrWhiteSpace(sequenceNumber))
                return Json(new LocationCheckResult { Success = false, Exists = false, Message = "Enter or scan a Location." });

            try
            {
                return Json(_repo.CheckLocation(sequenceNumber.Trim()));
            }
            catch (Exception ex)
            {
                return Json(new LocationCheckResult { Success = false, Exists = false, Message = "Lookup failed: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult BulkUpdateStoring([FromBody] StoringSubmitModel model)
        {
            var error = Validate(model);
            if (error != null)
                return Json(new StoringOperationResult { Success = false, Message = error });

            try
            {
                var createdBy = User?.Identity?.Name ?? "System";
                var storedCount = _repo.BulkStore(model, createdBy);

                if (storedCount == 0)
                    return Json(new StoringOperationResult { Success = false, Message = "No matching items were found to store." });

                return Json(new StoringOperationResult
                {
                    Success = true,
                    StoredCount = storedCount,
                    Message = $"Storing saved successfully. {storedCount} item(s) updated."
                });
            }
            catch (Exception ex)
            {
                return Json(new StoringOperationResult { Success = false, Message = "Save failed: " + ex.Message });
            }
        }

        private static string Validate(StoringSubmitModel model)
        {
            if (model == null) return "No data received.";
            if (model.LocationRefNoPairs == null || !model.LocationRefNoPairs.Any())
                return "Add at least one item before saving.";

            foreach (var p in model.LocationRefNoPairs)
            {
                if (string.IsNullOrWhiteSpace(p.Location)) return $"Missing Location (R# {p.ReferenceNumber}).";
                if (string.IsNullOrWhiteSpace(p.ReferenceNumber)) return "Missing R Number for one of the rows.";
            }
            return null;
        }
    }
}