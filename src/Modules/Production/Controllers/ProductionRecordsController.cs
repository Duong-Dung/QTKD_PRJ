using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Production.Services;

namespace Qtkd.Modules.Production.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/production/records")]
[Tags("Production")]
public class ProductionRecordsController(
    ProductionService service,
    ProductionCsvImportService csvImportService) : ControllerBase
{
    private Guid ActorId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? User.FindFirstValue("sub"), out var id) ? id : throw new UnauthorizedException();

    [HttpGet("csv-template")]
    public IActionResult DownloadCsvTemplate()
    {
        var bytes = csvImportService.BuildSampleTemplateBytes();
        return File(bytes, "text/csv; charset=utf-8", ProductionCsvImportService.TemplateFileName);
    }

    [HttpPost("import-csv")]
    [Consumes("multipart/form-data")]
    public async Task<ActionResult<ImportProductionCsvResultDto>> ImportCsv(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
        {
            throw new ValidationAppException("file", "Vui lòng chọn file CSV sản lượng để nhập.");
        }

        if (file.Length > ProductionCsvImportService.MaxFileSizeBytes)
        {
            throw new ValidationAppException("file", "Dung lượng file CSV vượt quá giới hạn 5 MB.");
        }

        if (!file.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationAppException("file", "Chỉ chấp nhận tệp định dạng .csv.");
        }

        await using var stream = file.OpenReadStream();
        var result = await csvImportService.ImportAsync(ActorId, stream, ct);
        return Ok(result);
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ProductionRecordDto>>> List(
        [FromQuery] Guid contractId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        Ok(await service.ListAsync(ActorId, contractId, from, to, ct));

    [HttpGet("totals")]
    public async Task<ActionResult<IReadOnlyList<ProductionTotalDto>>> Totals(
        [FromQuery] Guid contractId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        Ok(await service.TotalsAsync(ActorId, contractId, from, to, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ProductionRecordDto>> Get(Guid id, CancellationToken ct) =>
        Ok(await service.GetAsync(ActorId, id, ct));

    [HttpPost]
    public async Task<ActionResult<ProductionRecordDto>> Create(SaveProductionRecordRequest request, CancellationToken ct)
    {
        var result = await service.SaveAsync(ActorId, null, request, ct);
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ProductionRecordDto>> Update(Guid id, SaveProductionRecordRequest request, CancellationToken ct) =>
        Ok(await service.SaveAsync(ActorId, id, request, ct));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await service.DeleteAsync(ActorId, id, ct);
        return NoContent();
    }
}
