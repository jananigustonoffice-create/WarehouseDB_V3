using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using StoresManagementSystem.Models;
using StoresManagementSystem.Services;

namespace StoresManagementSystem.Attributes
{
    /// <summary>
    /// Usage:
    ///   [ScreenPermission("FACTORY", PermissionAction.View)]   on Index
    ///   [ScreenPermission("FACTORY", PermissionAction.Add)]    on Create
    ///   [ScreenPermission("FACTORY", PermissionAction.Edit)]   on Update
    ///   [ScreenPermission("FACTORY", PermissionAction.Delete)] on Delete
    /// </summary>
    public class ScreenPermissionAttribute : TypeFilterAttribute
    {
        public ScreenPermissionAttribute(string screenCode, PermissionAction action)
            : base(typeof(ScreenPermissionFilter))
        {
            Arguments = new object[] { screenCode, action };
        }
    }

    public class ScreenPermissionFilter : IAsyncAuthorizationFilter
    {
        private readonly string _screenCode;
        private readonly PermissionAction _action;
        private readonly IPermissionService _permissions;

        public ScreenPermissionFilter(string screenCode, PermissionAction action, IPermissionService permissions)
        {
            _screenCode = screenCode;
            _action = action;
            _permissions = permissions;
        }

        public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
        {
            var user = context.HttpContext.User;

            if (user?.Identity == null || !user.Identity.IsAuthenticated)
            {
                context.Result = new RedirectToActionResult("Index", "Login", null);
                return;
            }

            if (await _permissions.HasAsync(user, _screenCode, _action))
                return; // allowed

            var isAjax = context.HttpContext.Request.Headers["X-Requested-With"] == "XMLHttpRequest"
                      || context.HttpContext.Request.Headers["Accept"].ToString().Contains("application/json");

            if (isAjax)
            {
                context.Result = new JsonResult(new
                {
                    success = false,
                    message = $"You do not have permission to {_action.ToString().ToLower()} on this screen."
                })
                { StatusCode = 403 };
            }
            else
            {
                context.Result = new RedirectToActionResult("AccessDenied", "Home",
                    new { screen = _screenCode, action = _action.ToString() });
            }
        }
    }
}