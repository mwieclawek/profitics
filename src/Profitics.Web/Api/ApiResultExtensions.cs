using Profitics.Domain.Common;
using Microsoft.AspNetCore.Mvc;

namespace Profitics.Web.Api;

/// <summary>
/// Maps Domain/Application <see cref="Result"/> and <see cref="Error"/> values to HTTP ActionResults
/// with RFC 7807 ProblemDetails responses.
/// </summary>
public static class ApiResultExtensions
{
    public static IActionResult ToActionResult<T>(this Result<T> result, ControllerBase controller)
    {
        if (result.IsSuccess)
        {
            return controller.Ok(result.Value);
        }

        return result.Error.ToProblemResult(controller.HttpContext);
    }

    public static IActionResult ToCreatedResult<T>(
        this Result<T> result,
        ControllerBase controller,
        string actionName,
        Func<T, object?> routeValuesFactory)
    {
        if (result.IsSuccess)
        {
            return controller.CreatedAtAction(actionName, routeValuesFactory(result.Value), result.Value);
        }

        return result.Error.ToProblemResult(controller.HttpContext);
    }

    public static IActionResult ToNoContentResult(this Result result, ControllerBase controller)
    {
        if (result.IsSuccess)
        {
            return controller.NoContent();
        }

        return result.Error.ToProblemResult(controller.HttpContext);
    }

    public static IActionResult ToProblemResult(this Error error, HttpContext? httpContext = null)
    {
        var (statusCode, title) = error.Type switch
        {
            ErrorType.Validation => (StatusCodes.Status400BadRequest, "Validation Error"),
            ErrorType.Security => (StatusCodes.Status400BadRequest, "Security Violation"),
            ErrorType.NotFound => (StatusCodes.Status404NotFound, "Resource Not Found"),
            ErrorType.Conflict => (StatusCodes.Status409Conflict, "Conflict"),
            ErrorType.ExternalService => (StatusCodes.Status503ServiceUnavailable, "External Service Unavailable"),
            _ => (StatusCodes.Status500InternalServerError, "Internal Server Error")
        };

        var problemDetails = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = error.Message,
            Type = $"https://profitics.local/errors/{error.Code}",
            Instance = httpContext?.Request.Path.Value
        };

        problemDetails.Extensions["errorCode"] = error.Code;

        return new ObjectResult(problemDetails)
        {
            StatusCode = statusCode
        };
    }
}
