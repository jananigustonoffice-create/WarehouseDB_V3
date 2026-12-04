// Controllers/RegisterController.cs
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using StoresManagementSystem.Services;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace StoresManagementSystem.Controllers
{
    public class RegisterController : Controller
    {
        private readonly StoresDbContext _context;

        public RegisterController(StoresDbContext context)
        {
            _context = context;
        }

        // GET: Register
        public IActionResult Index()
        {
            PopulateDropdowns();
            return View();
        }

        // POST: Register
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Index(RegisterViewModel model)
        {
            if (ModelState.IsValid)
            {
                // Check if user already exists
                var existingUser = await _context.Register.FirstOrDefaultAsync(u => u.UserId == model.UserId);
                if (existingUser != null)
                {
                    ModelState.AddModelError("UserId", "User ID already exists");
                    PopulateDropdowns();
                    return View(model);
                }

                // Get department name
                var departments = GetDepartments();
                var departmentName = departments.FirstOrDefault(d => d.DepartmentCode == model.DepartmentCode)?.DepartmentName;

                // Create new user
                var newUser = new Register
                {
                    UserId = model.UserId,
                    Password = PasswordHelper.Hash(model.Password),
                    FactoryCode = model.FactoryCode,
                    DepartmentCode = model.DepartmentCode,
                    DepartmentName = departmentName,
                    Role = model.Role,
                    IsActive = model.IsActive,
                    CreatedDate = System.DateTime.Now
                };

                _context.Register.Add(newUser);
                await _context.SaveChangesAsync();

                // Show success message and clear form
                TempData["SuccessMessage"] = $"User '{model.UserId}' has been registered successfully!";

                // Redirect to GET action to clear form
                return RedirectToAction("Index");
            }

            // If we got this far, something failed; redisplay form
            PopulateDropdowns();
            return View(model);
        }

        private void PopulateDropdowns()
        {
            ViewBag.Factories = _context.Factory
                .Select(f => new FactoryViewModel
                {
                    FactoryCode = f.FactoryCode,
                    FactoryName = f.FactoryName
                })
                .ToList();

            ViewBag.Departments = GetDepartments();
            ViewBag.Roles = GetRoles();
        }

        private List<DepartmentViewModel> GetDepartments()
        {
            return new List<DepartmentViewModel>
            {
                new DepartmentViewModel { DepartmentCode = "CUT", DepartmentName = "Cutting" },
                new DepartmentViewModel { DepartmentCode = "STR", DepartmentName = "Stores" },
                new DepartmentViewModel { DepartmentCode = "INS", DepartmentName = "Inspection" },
                new DepartmentViewModel { DepartmentCode = "MER", DepartmentName = "Merchandising" },
                new DepartmentViewModel { DepartmentCode = "PRO", DepartmentName = "Production" },
                new DepartmentViewModel { DepartmentCode = "MNT", DepartmentName = "Maintenance" },
                new DepartmentViewModel { DepartmentCode = "ITDep", DepartmentName = "ITDepartment" }
            };
        }

        private List<RoleViewModel> GetRoles()
        {
            return new List<RoleViewModel>
            {
                new RoleViewModel { RoleCode = "WM", RoleName = "Warehouse Manager" },
                new RoleViewModel { RoleCode = "WE", RoleName = "Warehouse Executive" },
                new RoleViewModel { RoleCode = "IM", RoleName = "Inspection Manager" },
                new RoleViewModel { RoleCode = "IE", RoleName = "Inspection Executive" },
                new RoleViewModel { RoleCode = "CE", RoleName = "Cutting Executive" },
                new RoleViewModel { RoleCode = "PE", RoleName = "Production Executive" },
                new RoleViewModel { RoleCode = "ME", RoleName = "ME Executive" },
                new RoleViewModel { RoleCode = "IT", RoleName = "Admin" }
            };
        }
    }
}