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
        result.ToHttpResult(http, value => TypedResults.Ok(value));

    public static IResult ToHttpResult<T>(this Result<T> result, HttpContext http, Func<T, IResult> onSuccess) =>
        result.TryGetValue(out var value)
            ? onSuccess(value)
            : http.RequestServices.GetRequiredService<ResultProblemMapper>().Map(result.Exception, http);

    public static IResult ToHttpResult(this Result result, HttpContext http) =>
        result.IsSuccess
            ? TypedResults.Ok()
            : http.RequestServices.GetRequiredService<ResultProblemMapper>().Map(result.Exception, http);
}
