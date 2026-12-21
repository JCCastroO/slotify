using OperationResult;

namespace Slotify.Api.Errors;

public static class ResultHttpExtensions
{
    public static IServiceCollection AddResultProblemDetails(this IServiceCollection services)
    {
        services.AddProblemDetails();
        services.AddSingleton<ApiMetrics>();
        services.AddSingleton<ResultProblemMapper>();
        services.AddExceptionHandler<UnhandledExceptionHandler>();
        return services;
    }

    public static IResult ToHttpResult<T>(this Result<T> result, HttpContext http) =>
        result.TryGetValue(out var value)
            ? TypedResults.Ok(value)
            : http.RequestServices.GetRequiredService<ResultProblemMapper>().Map(result.Exception, http);
}
