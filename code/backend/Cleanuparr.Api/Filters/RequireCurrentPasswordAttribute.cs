using Cleanuparr.Api.Features.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Cleanuparr.Api.Filters;

/// <summary>
/// Applies <see cref="CurrentPasswordService"/> to an action.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RequireCurrentPasswordAttribute : Attribute, IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        CurrentPasswordService currentPasswordService =
            context.HttpContext.RequestServices.GetRequiredService<CurrentPasswordService>();

        IActionResult? failure = await currentPasswordService.ValidateAsync(context.HttpContext);
        if (failure is not null)
        {
            context.Result = failure;
            return;
        }

        await next();
    }
}
