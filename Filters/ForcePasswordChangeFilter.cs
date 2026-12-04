using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace StoresManagementSystem.Filters
{
    // Redirects any authenticated user flagged with an admin-issued temporary
    // password straight to the change-password screen until they set their own.
    public class ForcePasswordChangeFilter : IAsyncActionFilter
    {
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var user = context.HttpContext.User;

            if (user.Identity?.IsAuthenticated == true &&
                user.FindFirst("ForcePasswordChange")?.Value == "True")
            {
                var controller = context.RouteData.Values["controller"]?.ToString();
                var action = context.RouteData.Values["action"]?.ToString();

                var allowed = controller == "Login" &&
                    (action == "ChangePassword" || action == "Logout");

                if (!allowed)
                {
                    context.Result = new RedirectToActionResult("ChangePassword", "Login", null);
                    return;
                }
            }

            await next();
        }
    }
}
