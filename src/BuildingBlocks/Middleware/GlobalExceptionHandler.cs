using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Qtkd.BuildingBlocks.Exceptions;

namespace Qtkd.BuildingBlocks.Middleware;

/// <summary>
/// Bộ xử lý ngoại lệ toàn cục theo chuẩn RFC 7807 (ProblemDetails).
/// Bắt mọi exception trong pipeline, ghi log có cấu trúc qua Serilog và trả về định dạng chuẩn.
/// </summary>
public class GlobalExceptionHandler : IExceptionHandler
{
    private readonly ILogger<GlobalExceptionHandler> _logger;
    private readonly IHostEnvironment _environment;

    public GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger, IHostEnvironment environment)
    {
        _logger = logger;
        _environment = environment;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var traceId = Activity.Current?.Id ?? httpContext.TraceIdentifier;

        var problemDetails = new ProblemDetails
        {
            Instance = httpContext.Request.Path,
            Extensions =
            {
                ["traceId"] = traceId,
                ["timestamp"] = DateTimeOffset.UtcNow
            }
        };

        switch (exception)
        {
            case ValidationAppException valEx:
                httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
                problemDetails.Status = StatusCodes.Status400BadRequest;
                problemDetails.Title = valEx.Title;
                problemDetails.Detail = valEx.Message;
                problemDetails.Type = "https://datatracker.ietf.org/doc/html/rfc7231#section-6.5.1";
                problemDetails.Extensions["errors"] = valEx.Errors;
                _logger.LogWarning(exception, "Dữ liệu yêu cầu không hợp lệ tại {Path}. TraceId: {TraceId}", httpContext.Request.Path, traceId);
                break;

            case UnprocessableEntityException unprocEx:
                httpContext.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
                problemDetails.Status = StatusCodes.Status422UnprocessableEntity;
                problemDetails.Title = unprocEx.Title;
                problemDetails.Detail = unprocEx.Message;
                problemDetails.Type = "https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.21";
                if (unprocEx.Reasons.Count > 0)
                {
                    problemDetails.Extensions["missingConditions"] = unprocEx.Reasons;
                }
                if (unprocEx.Errors.Count > 0)
                {
                    problemDetails.Extensions["errors"] = unprocEx.Errors;
                }
                _logger.LogWarning(exception, "Yêu cầu vi phạm điều kiện nghiệp vụ [422] tại {Path}: {Message}. TraceId: {TraceId}",
                    httpContext.Request.Path, unprocEx.Message, traceId);
                break;

            case AppException appEx:
                httpContext.Response.StatusCode = (int)appEx.StatusCode;
                problemDetails.Status = (int)appEx.StatusCode;
                problemDetails.Title = appEx.Title;
                problemDetails.Detail = appEx.Message;
                problemDetails.Type = $"https://httpstatuses.com/{(int)appEx.StatusCode}";
                _logger.LogWarning(exception, "Lỗi nghiệp vụ [{StatusCode}] tại {Path}: {Message}. TraceId: {TraceId}", 
                    (int)appEx.StatusCode, httpContext.Request.Path, appEx.Message, traceId);
                break;

            case DbUpdateException dbEx when dbEx.InnerException is PostgresException pgEx && pgEx.SqlState is "23P01" or "23505":
                httpContext.Response.StatusCode = StatusCodes.Status409Conflict;
                problemDetails.Status = StatusCodes.Status409Conflict;
                problemDetails.Title = "Xung đột dữ liệu";
                problemDetails.Type = "https://httpstatuses.com/409";
                problemDetails.Detail = ResolvePostgresConflictMessage(pgEx);
                _logger.LogWarning(exception, "Vi phạm ràng buộc PostgreSQL [{SqlState}/{Constraint}] tại {Path}. TraceId: {TraceId}",
                    pgEx.SqlState, pgEx.ConstraintName, httpContext.Request.Path, traceId);
                break;

            case OperationCanceledException:
                httpContext.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
                problemDetails.Status = StatusCodes.Status499ClientClosedRequest;
                problemDetails.Title = "Yêu cầu bị hủy";
                problemDetails.Detail = "Thao tác đã bị hủy bởi phía người dùng hoặc hết thời gian chờ.";
                _logger.LogInformation("Request bị hủy bởi client tại {Path}. TraceId: {TraceId}", httpContext.Request.Path, traceId);
                break;

            default:
                httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
                problemDetails.Status = StatusCodes.Status500InternalServerError;
                problemDetails.Title = "Lỗi hệ thống máy chủ nội bộ";
                problemDetails.Type = "https://datatracker.ietf.org/doc/html/rfc7231#section-6.6.1";
                problemDetails.Detail = _environment.IsDevelopment()
                    ? $"{exception.Message} \n {exception.StackTrace}"
                    : "Đã xảy ra sự cố không mong muốn. Vui lòng liên hệ quản trị viên kèm mã TraceId để được hỗ trợ.";
                _logger.LogError(exception, "Lỗi chưa được xử lý tại {Path}. TraceId: {TraceId}", httpContext.Request.Path, traceId);
                break;
        }

        httpContext.Response.ContentType = "application/problem+json";
        await httpContext.Response.WriteAsJsonAsync(problemDetails, cancellationToken: cancellationToken);

        return true;
    }

    private static string ResolvePostgresConflictMessage(PostgresException pgEx)
    {
        return pgEx.ConstraintName switch
        {
            "ex_price_lists_effective_no_overlap" =>
                "Khoảng hiệu lực bị chồng với một bảng giá đang có hiệu lực cùng hợp đồng và nhóm dịch vụ (PRC-03).",
            "uq_price_lists_code_version" =>
                "Phiên bản bảng giá này vừa được tạo trùng lặp, vui lòng tải lại và thử lại.",
            "ex_billing_periods_no_overlap" =>
                "Khoảng thời gian của kỳ thanh toán bị chồng với một kỳ khác trong cùng hợp đồng.",
            "ix_billing_periods_contract_id_period_code" =>
                "Mã kỳ thanh toán đã tồn tại trên hợp đồng này.",
            "ix_payment_statements_active_contract_period" =>
                "Hợp đồng và kỳ này đã có bảng thanh toán đang hoạt động (chưa hủy).",
            "ix_payment_statements_statement_number" =>
                "Số bảng thanh toán bị trùng lặp, vui lòng thử lại.",
            _ when pgEx.SqlState == "23P01" =>
                "Dữ liệu bị chồng khoảng thời gian/giá trị với bản ghi hiện có.",
            _ => "Dữ liệu bị trùng lặp với bản ghi đã tồn tại trong hệ thống."
        };
    }
}
