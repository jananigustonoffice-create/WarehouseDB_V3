using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using StoresManagementSystem.Services;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace StoresManagementSystem.Controllers
{
    public class LoginController : Controller
    {
        private readonly StoresDbContext _context;
        private readonly ILogger<LoginController> _logger;

        // ✅ Roles allowed to access User Management (Managers + IT)
        public static readonly string[] AdminRoles = new[] { "WM", "IM", "IT" };

        public LoginController(StoresDbContext context, ILogger<LoginController> logger)
        {
            _context = context;
            _logger = logger;
        }

        // GET: Login
        [AllowAnonymous]
        public IActionResult Index()
        {
            if (User.Identity?.IsAuthenticated == true)
            {
                return RedirectToAction("Index", "Home");
            }
            PopulateFactories();
            return View();
        }

        // POST: Login
        [HttpPost]
        [ValidateAntiForgeryToken]
        [AllowAnonymous]
        public async Task<IActionResult> Index(LoginViewModel model)
        {
            _logger.LogInformation("Login POST started for UserId: {UserId}, Factory: {FactoryCode}",
                model.UserId, model.FactoryCode);

            if (!ModelState.IsValid)
            {
                _logger.LogWarning("Model state invalid for UserId: {UserId}. Errors: {Errors}",
                    model.UserId, string.Join(", ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage)));
                PopulateFactories();
                return View(model);
            }

            model.UserId = model.UserId?.Trim();
            model.Password = model.Password?.Trim();
            model.FactoryCode = model.FactoryCode?.Trim();
            model.Role = model.Role?.Trim();

            if (!await _context.Database.CanConnectAsync())
            {
                _logger.LogError("Database connection failed");
                ModelState.AddModelError(string.Empty, "Database connection failed. Please contact administrator.");
                PopulateFactories();
                return View(model);
            }

            var user = await _context.Register
                .AsNoTracking()
                .FirstOrDefaultAsync(u =>
                    u.UserId == model.UserId &&
                    u.FactoryCode == model.FactoryCode &&
                    u.IsActive == true);

            if (user == null)
            {
                _logger.LogWarning("User not found or inactive: '{UserId}' in factory '{FactoryCode}'",
                    model.UserId, model.FactoryCode);
                ModelState.AddModelError(string.Empty, "Invalid Factory or User ID");
                PopulateFactories();
                return View(model);
            }

            if (string.IsNullOrEmpty(user.Role))
            {
                _logger.LogError("CRITICAL ERROR: User '{UserId}' has a NULL or EMPTY Role.", user.UserId);
                ModelState.AddModelError(string.Empty, "Account misconfigured (Role missing). Contact admin.");
                PopulateFactories();
                return View(model);
            }

            if (user.Role != model.Role)
            {
                _logger.LogWarning("Role mismatch for '{UserId}'.", user.UserId);
                ModelState.AddModelError(string.Empty, "User role mismatch. Please refresh and try again.");
                PopulateFactories();
                return View(model);
            }

            if (string.IsNullOrEmpty(user.Password))
            {
                _logger.LogError("CRITICAL ERROR: User '{UserId}' has NULL Password.", user.UserId);
                ModelState.AddModelError(string.Empty, "Account misconfigured (Password missing). Contact admin.");
                PopulateFactories();
                return View(model);
            }

            if (!PasswordHelper.Verify(model.Password, user.Password))
            {
                _logger.LogWarning("Password MISMATCH for user: '{UserId}'.", user.UserId);
                ModelState.AddModelError(string.Empty, "Invalid password. Please try again.");
                PopulateFactories();
                return View(model);
            }

            _logger.LogInformation("Password VERIFIED for user: '{UserId}'.", user.UserId);

            // Legacy plain-text password: upgrade it to a bcrypt hash now that it's verified.
            if (!PasswordHelper.IsHashed(user.Password))
            {
                var trackedUser = await _context.Register.FirstOrDefaultAsync(u => u.Id == user.Id);
                if (trackedUser != null)
                {
                    trackedUser.Password = PasswordHelper.Hash(model.Password);
                    await _context.SaveChangesAsync();
                    _logger.LogInformation("Upgraded legacy plain-text password to hashed for user '{UserId}'.", user.UserId);
                }
            }

            var roleName = GetRoleName(user.Role);

            var sessionId = Guid.NewGuid().ToString("N");

            // ✅ Flag stored as a claim so views/controllers can check it cheaply
            var isAdmin = AdminRoles.Contains(user.Role, StringComparer.OrdinalIgnoreCase);

            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.UserId ?? string.Empty),
                new Claim(ClaimTypes.Name, user.UserId ?? string.Empty),
                new Claim("FactoryCode", user.FactoryCode ?? string.Empty),
                new Claim("DepartmentCode", user.DepartmentCode ?? string.Empty),
                new Claim("DepartmentName", user.DepartmentName ?? string.Empty),
                new Claim(ClaimTypes.Role, user.Role ?? string.Empty),
                new Claim("RoleName", roleName),
                new Claim("IsActive", user.IsActive.ToString()),
                new Claim("LoginTime", DateTime.UtcNow.ToString("o")),
                new Claim("SessionId", sessionId),
                new Claim("CanManageUsers", isAdmin.ToString()),   // ✅ ADD
                new Claim("ForcePasswordChange", user.ForcePasswordChange.ToString())
            };

            var claimsIdentity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);

            var authProperties = new AuthenticationProperties
            {
                AllowRefresh = true
            };

            // Both branches keep the user logged in for 2 days (matching
            // Program.cs's cookie ExpireTimeSpan/Session IdleTimeout) so a
            // plain login doesn't get force-logged-out after 30 minutes of
            // inactivity. RememberMe's only remaining effect is IsPersistent:
            // whether the cookie survives closing the browser.
            authProperties.IsPersistent = model.RememberMe;
            authProperties.ExpiresUtc = DateTimeOffset.UtcNow.AddDays(2);

            HttpContext.Session.SetString("AuthSessionId", sessionId);
            HttpContext.Session.SetString("UserId", user.UserId ?? "");

            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(claimsIdentity),
                authProperties);

            _logger.LogInformation("User '{UserId}' from factory '{FactoryCode}' logged in. Role: {Role}, Admin: {IsAdmin}, RememberMe: {RememberMe}",
                user.UserId, user.FactoryCode, user.Role, isAdmin, model.RememberMe);

            TempData["SuccessMessage"] = $"Login successful! Welcome {user.UserId} ({roleName}).";

            return RedirectToAction("Index", "Home");
        }

        // GET: Forgot Password
        [AllowAnonymous]
        [HttpGet]
        public IActionResult ForgotPassword()
        {
            PopulateFactories();
            return View();
        }

        // POST: Forgot Password
        [HttpPost]
        [ValidateAntiForgeryToken]
        [AllowAnonymous]
        public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel model)
        {
            if (!ModelState.IsValid)
            {
                PopulateFactories();
                return View(model);
            }

            model.UserId = model.UserId?.Trim();
            model.FactoryCode = model.FactoryCode?.Trim();

            var user = await _context.Register
                .AsNoTracking()
                .FirstOrDefaultAsync(u =>
                    u.UserId == model.UserId &&
                    u.FactoryCode == model.FactoryCode &&
                    u.IsActive == true);

            if (user == null)
            {
                ModelState.AddModelError(string.Empty, "No active account found for that Factory and User ID.");
                PopulateFactories();
                return View(model);
            }

            var alreadyPending = await _context.PasswordResetRequests
                .AnyAsync(r => r.UserId == user.UserId && r.Status == "Pending");

            if (alreadyPending)
            {
                TempData["SuccessMessage"] = "A reset request for this account is already pending with your administrator.";
                return RedirectToAction("Index");
            }

            _context.PasswordResetRequests.Add(new PasswordResetRequest
            {
                UserId = user.UserId,
                FactoryCode = user.FactoryCode,
                DepartmentName = user.DepartmentName,
                RequestedDate = DateTime.Now,
                Status = "Pending"
            });
            await _context.SaveChangesAsync();

            _logger.LogInformation("Password reset requested for user '{UserId}' in factory '{FactoryCode}'.", user.UserId, user.FactoryCode);

            TempData["SuccessMessage"] = "Your request has been submitted. Please contact your Warehouse/IT Administrator to complete the reset.";
            return RedirectToAction("Index");
        }

        // GET: Pending reset requests (admin only)
        [Authorize(Roles = "IT")]
        [HttpGet]
        public async Task<IActionResult> ResetRequests()
        {
            var requests = await _context.PasswordResetRequests
                .AsNoTracking()
                .Where(r => r.Status == "Pending")
                .OrderBy(r => r.RequestedDate)
                .ToListAsync();

            var userIds = requests.Select(r => r.UserId).ToList();
            var roles = await _context.Register
                .AsNoTracking()
                .Where(u => userIds.Contains(u.UserId))
                .ToDictionaryAsync(u => u.UserId, u => u.Role);

            var model = requests.Select(r => new PendingResetRequestViewModel
            {
                Id = r.Id,
                UserId = r.UserId,
                FactoryCode = r.FactoryCode,
                DepartmentName = r.DepartmentName,
                Role = roles.TryGetValue(r.UserId, out var role) ? GetRoleName(role) : "",
                RequestedDate = r.RequestedDate
            }).ToList();

            return View(model);
        }

        // POST: Resolve a reset request by setting a temporary password (admin only)
        [Authorize(Roles = "IT")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResolveResetRequest(ResolveResetRequestViewModel model)
        {
            if (!ModelState.IsValid)
            {
                TempData["ErrorMessage"] = "Enter a temporary password of at least 4 characters.";
                return RedirectToAction("ResetRequests");
            }

            var request = await _context.PasswordResetRequests
                .FirstOrDefaultAsync(r => r.Id == model.RequestId && r.Status == "Pending");

            if (request == null)
            {
                TempData["ErrorMessage"] = "Request not found or already processed.";
                return RedirectToAction("ResetRequests");
            }

            var user = await _context.Register
                .FirstOrDefaultAsync(u => u.UserId == request.UserId && u.FactoryCode == request.FactoryCode);

            if (user == null)
            {
                TempData["ErrorMessage"] = "The user account for this request no longer exists.";
                return RedirectToAction("ResetRequests");
            }

            user.Password = PasswordHelper.Hash(model.NewPassword);
            user.ForcePasswordChange = true;

            request.Status = "Completed";
            request.ProcessedBy = User.Identity?.Name;
            request.ProcessedDate = DateTime.Now;

            await _context.SaveChangesAsync();

            _logger.LogInformation("Admin '{Admin}' reset password for user '{UserId}'.", User.Identity?.Name, user.UserId);

            TempData["SuccessMessage"] = $"Temporary password set for '{user.UserId}'. They must change it at next login.";
            return RedirectToAction("ResetRequests");
        }

        // POST: Reject a reset request (admin only)
        [Authorize(Roles = "IT")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RejectResetRequest(int requestId)
        {
            var request = await _context.PasswordResetRequests
                .FirstOrDefaultAsync(r => r.Id == requestId && r.Status == "Pending");

            if (request != null)
            {
                request.Status = "Rejected";
                request.ProcessedBy = User.Identity?.Name;
                request.ProcessedDate = DateTime.Now;
                await _context.SaveChangesAsync();
            }

            TempData["SuccessMessage"] = "Request rejected.";
            return RedirectToAction("ResetRequests");
        }

        // GET: Change Password (self-service, also enforced after an admin reset)
        [Authorize]
        [HttpGet]
        public IActionResult ChangePassword()
        {
            return View();
        }

        // POST: Change Password
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePassword(ChangePasswordViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            var userId = User.Identity?.Name;
            var factoryCode = User.FindFirst("FactoryCode")?.Value;

            var user = await _context.Register
                .FirstOrDefaultAsync(u => u.UserId == userId && u.FactoryCode == factoryCode);

            if (user == null)
            {
                ModelState.AddModelError(string.Empty, "Account not found.");
                return View(model);
            }

            user.Password = PasswordHelper.Hash(model.NewPassword);
            user.ForcePasswordChange = false;
            await _context.SaveChangesAsync();

            _logger.LogInformation("User '{UserId}' changed their password.", user.UserId);

            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            HttpContext.Session.Clear();

            TempData["SuccessMessage"] = "Password changed successfully. Please log in with your new password.";
            return RedirectToAction("Index");
        }

        // AJAX: Get users by factory
        [AllowAnonymous]
        [HttpGet]
        public async Task<IActionResult> GetUsersByFactory(string factoryCode)
        {
            try
            {
                if (string.IsNullOrEmpty(factoryCode))
                    return Json(new { error = "Factory code is required" });

                var users = await _context.Register
                    .AsNoTracking()
                    .Where(u => u.FactoryCode == factoryCode && u.IsActive == true)
                    .OrderBy(u => u.UserId)
                    .Select(u => new { u.UserId, u.Role })
                    .ToListAsync();

                return Json(users);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting users for factory {FactoryCode}", factoryCode);
                return Json(new { error = "Error loading users." });
            }
        }

        // AJAX: Get user details
        [AllowAnonymous]
        [HttpGet]
        public async Task<IActionResult> GetUserDetails(string factoryCode, string userId)
        {
            try
            {
                if (string.IsNullOrEmpty(factoryCode) || string.IsNullOrEmpty(userId))
                    return Json(new { error = "Factory code and user ID are required" });

                var user = await _context.Register
                    .AsNoTracking()
                    .FirstOrDefaultAsync(u =>
                        u.FactoryCode == factoryCode &&
                        u.UserId == userId &&
                        u.IsActive == true);

                if (user == null)
                    return Json(new { error = "User not found or inactive" });

                return Json(new UserInfoResponse
                {
                    UserId = user.UserId,
                    Role = user.Role,
                    RoleName = GetRoleName(user.Role),
                    DepartmentCode = user.DepartmentCode,
                    DepartmentName = user.DepartmentName,
                    IsActive = user.IsActive
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting user details");
                return Json(new { error = "Error loading user details" });
            }
        }

        // POST: Logout
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            try
            {
                var userId = User.Identity?.Name ?? "Unknown";
                var factoryCode = User.FindFirst("FactoryCode")?.Value ?? "Unknown";

                HttpContext.Session.Clear();

                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

                _logger.LogInformation("User {UserId} from factory {FactoryCode} logged out.", userId, factoryCode);
                TempData["SuccessMessage"] = "You have been logged out successfully.";

                return RedirectToAction("Index", "Login");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during logout");
                TempData["ErrorMessage"] = "Error during logout. Please try again.";
                return RedirectToAction("Index", "Login");
            }
        }

        // GET: Access Denied
        [AllowAnonymous]
        [HttpGet]
        public IActionResult AccessDenied()
        {
            return View();
        }

        // GET: Test database connection
        [AllowAnonymous]
        [HttpGet]
        public async Task<IActionResult> TestConnection()
        {
            try
            {
                var canConnect = await _context.Database.CanConnectAsync();
                var factories = await _context.Factory.CountAsync();
                var users = await _context.Register.CountAsync();
                var activeUsers = await _context.Register.CountAsync(u => u.IsActive == true);

                return Json(new
                {
                    DatabaseConnected = canConnect,
                    FactoryCount = factories,
                    UserCount = users,
                    ActiveUserCount = activeUsers,
                    Timestamp = DateTime.UtcNow.ToString("o")
                });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message });
            }
        }

        private void PopulateFactories()
        {
            try
            {
                var factories = _context.Factory
                    .AsNoTracking()
                    .OrderBy(f => f.FactoryName)
                    .Select(f => new FactoryViewModel
                    {
                        FactoryCode = f.FactoryCode,
                        FactoryName = f.FactoryName
                    })
                    .ToList();

                ViewBag.Factories = factories;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading factories");
                ViewBag.Factories = new List<FactoryViewModel>();
            }
        }

        private string GetRoleName(string roleCode)
        {
            try
            {
                var roles = GetRoles();
                return roles.FirstOrDefault(r => r.RoleCode == roleCode)?.RoleName ?? roleCode;
            }
            catch
            {
                return roleCode;
            }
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
                new RoleViewModel { RoleCode = "IT", RoleName = "IT Administrator" }   // ✅ ADD
            };
        }
    }
}