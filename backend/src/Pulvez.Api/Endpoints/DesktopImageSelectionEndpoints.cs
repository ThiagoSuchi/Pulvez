using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Pulvez.Api.Configuration;
using Pulvez.Api.Contracts.Images;
using Pulvez.Api.Services;

namespace Pulvez.Api.Endpoints;

public static class DesktopImageSelectionEndpoints
{
    private const string TokenHeaderName = "X-Pulvez-Desktop-Token";

    public static IEndpointRouteBuilder MapDesktopImageSelectionEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/desktop/image-selections", RegisterSelectionAsync);
        return endpoints;
    }

    private static IResult RegisterSelectionAsync(
        DesktopImageSelectionRequestDto? request,
        HttpContext context,
        IOptions<DesktopBridgeOptions> options,
        DesktopImageSelectionService selectionService)
    {
        var expectedToken = options.Value.Token;
        var providedToken = context.Request.Headers[TokenHeaderName].ToString();
        if (string.IsNullOrEmpty(expectedToken) ||
            string.IsNullOrEmpty(providedToken) ||
            !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(providedToken),
                Encoding.UTF8.GetBytes(expectedToken)))
        {
            return Results.NotFound();
        }

        if (request is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["selection"] = ["A seleção de arquivos é obrigatória."],
            });
        }

        if (!selectionService.TryRegister(request, out var selection, out var error))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["selection"] = [error ?? "A seleção de arquivos é inválida."],
            });
        }

        return Results.Ok(selection);
    }
}
