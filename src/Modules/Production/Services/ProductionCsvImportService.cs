using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Production.Entities;
using Qtkd.Modules.Production.Persistence;

namespace Qtkd.Modules.Production.Services;

/// <summary>
/// TASK-79: Nhập sản lượng hàng loạt từ file CSV.
/// - Kiểm tra từng dòng, thu thập toàn bộ lỗi kèm số dòng (1-based).
/// - Chặn nhập vào ngày thuộc kỳ đã chốt (Closed / IsLocked).
/// - Nhập hàng loạt trong một transaction duy nhất; có bất kỳ lỗi nào thì không nhập dòng nào.
/// </summary>
public sealed class ProductionCsvImportService(
    ProductionDbContext db,
    ContractsDbContext contracts,
    PricingDbContext pricing,
    IdentityDbContext identity,
    IProductionPeriodGuard periods,
    TimeProvider clock)
{
    public const string TemplateFileName = "production-import-template.csv";
    public const int MaxRowsPerImport = 5_000;
    public const long MaxFileSizeBytes = 5 * 1024 * 1024; // 5 MB

    private static readonly string[] ExpectedHeaders =
    [
        "ContractCode",
        "ServiceCode",
        "OccurredOn",
        "Quantity",
        "UnitCode",
        "Note"
    ];

    private static readonly string[] SupportedDateFormats =
    [
        "yyyy-MM-dd",
        "dd/MM/yyyy",
        "d/M/yyyy",
        "yyyy/MM/dd"
    ];

    public byte[] BuildSampleTemplateBytes()
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", ExpectedHeaders));
        sb.AppendLine("HD-2026-0001,BX_CONT_20,2026-03-05,12.5,CONTAINER,Bốc xếp container tàu chuyến 01");
        sb.AppendLine("HD-2026-0001,BX_CONT_20,2026-03-06,8,CONTAINER,Bốc xếp container ca chiều");
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
    }

    public async Task<ImportProductionCsvResultDto> ImportAsync(
        Guid actorId,
        Stream csvStream,
        CancellationToken ct = default)
    {
        await AuthorizeAsync(actorId, ct);

        if (csvStream is null || !csvStream.CanRead)
        {
            throw new ValidationAppException("file", "File CSV không hợp lệ hoặc không thể đọc.");
        }

        using var reader = new StreamReader(csvStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var rawLines = new List<(int LineNumber, string Content)>();
        var lineNo = 0;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            lineNo++;
            if (lineNo == 1 && line.Length > 0 && line[0] == '\uFEFF')
            {
                line = line[1..];
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            rawLines.Add((lineNo, line));
        }

        if (rawLines.Count == 0)
        {
            throw new ValidationAppException("file", "File CSV trống, không có dữ liệu.");
        }

        var headerLine = rawLines[0];
        var delimiter = DetectDelimiter(headerLine.Content);
        var headerFields = ParseCsvLine(headerLine.Content, delimiter);
        ValidateHeader(headerFields, headerLine.LineNumber);

        var dataLines = rawLines.Skip(1).ToList();
        if (dataLines.Count == 0)
        {
            throw new ValidationAppException("file", "File CSV không có dòng dữ liệu nào ngoài dòng tiêu đề.");
        }

        if (dataLines.Count > MaxRowsPerImport)
        {
            throw new ValidationAppException("file", $"File CSV vượt quá giới hạn tối đa {MaxRowsPerImport} dòng mỗi lần nhập (file hiện có {dataLines.Count} dòng).");
        }

        // Nạp trước danh mục để kiểm tra nhanh và nhất quán toàn bộ file
        var allContracts = await contracts.Contracts
            .AsNoTracking()
            .ToListAsync(ct);
        var contractsByCode = allContracts
            .Where(c => !string.IsNullOrWhiteSpace(c.Code))
            .GroupBy(c => c.Code.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var contractsById = allContracts.ToDictionary(c => c.Id);

        var allServices = await pricing.ServiceCatalogItems
            .AsNoTracking()
            .ToListAsync(ct);
        var servicesByCode = allServices
            .Where(s => !string.IsNullOrWhiteSpace(s.Code))
            .GroupBy(s => s.Code.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var servicesById = allServices.ToDictionary(s => s.Id);

        var allUnits = await pricing.UnitsOfMeasure
            .AsNoTracking()
            .ToListAsync(ct);

        var priceItems = await pricing.PriceItems
            .AsNoTracking()
            .Where(pi => pi.PriceList != null)
            .Select(pi => new
            {
                ContractId = pi.PriceList!.ContractId,
                pi.ServiceCatalogItemId,
                pi.UnitOfMeasureId,
                pi.ServiceCode,
                pi.Unit
            })
            .ToListAsync(ct);

        var priceItemKeysById = priceItems
            .Where(x => x.ServiceCatalogItemId.HasValue && x.UnitOfMeasureId.HasValue)
            .Select(x => (x.ContractId, x.ServiceCatalogItemId!.Value, x.UnitOfMeasureId!.Value))
            .ToHashSet();

        var priceItemKeysByCode = priceItems
            .Where(x => !string.IsNullOrWhiteSpace(x.ServiceCode) && !string.IsNullOrWhiteSpace(x.Unit))
            .Select(x => (x.ContractId, x.ServiceCode.Trim().ToUpperInvariant(), x.Unit.Trim().ToUpperInvariant()))
            .ToHashSet();

        var closedPeriods = await LoadClosedPeriodsAsync(ct);

        var today = GetHoChiMinhToday();
        var rowErrors = new List<ProductionCsvRowErrorDto>();
        var pendingRecords = new List<ProductionRecord>(dataLines.Count);

        foreach (var (currentLine, content) in dataLines)
        {
            List<string> fields;
            try
            {
                fields = ParseCsvLine(content, delimiter);
            }
            catch (FormatException ex)
            {
                rowErrors.Add(new ProductionCsvRowErrorDto(currentLine, "Row", $"Cú pháp CSV không hợp lệ: {ex.Message}"));
                continue;
            }

            if (fields.Count < 5 || fields.Count > 6)
            {
                rowErrors.Add(new ProductionCsvRowErrorDto(
                    currentLine,
                    "Row",
                    $"Số cột không hợp lệ (nhận được {fields.Count}, yêu cầu 5 hoặc 6 cột: ContractCode, ServiceCode, OccurredOn, Quantity, UnitCode[, Note])."));
                continue;
            }

            var contractRaw = fields[0].Trim();
            var serviceRaw = fields[1].Trim();
            var occurredOnRaw = fields[2].Trim();
            var quantityRaw = fields[3].Trim();
            var unitRaw = fields[4].Trim();
            var noteRaw = fields.Count >= 6 ? fields[5].Trim() : string.Empty;

            var rowValid = true;

            // 1. Hợp đồng
            Contract? contract = null;
            if (string.IsNullOrWhiteSpace(contractRaw))
            {
                rowErrors.Add(new ProductionCsvRowErrorDto(currentLine, "ContractCode", "Mã hợp đồng không được để trống."));
                rowValid = false;
            }
            else if (Guid.TryParse(contractRaw, out var contractId) && contractsById.TryGetValue(contractId, out var byId))
            {
                contract = byId;
            }
            else if (contractsByCode.TryGetValue(contractRaw, out var byCode))
            {
                contract = byCode;
            }
            else
            {
                rowErrors.Add(new ProductionCsvRowErrorDto(currentLine, "ContractCode", $"Không tìm thấy hợp đồng '{contractRaw}'."));
                rowValid = false;
            }

            if (contract is not null &&
                (contract.Status != ContractStatus.Active || today < contract.EffectiveFrom || today > contract.EffectiveTo))
            {
                rowErrors.Add(new ProductionCsvRowErrorDto(
                    currentLine,
                    "ContractCode",
                    $"Hợp đồng '{contract.Code}' không ở trạng thái hiệu lực (Active và ngày hiện tại nằm trong thời hạn hợp đồng)."));
                rowValid = false;
            }

            // 2. Ngày phát sinh
            DateOnly occurredOn = default;
            if (string.IsNullOrWhiteSpace(occurredOnRaw) ||
                !DateOnly.TryParseExact(occurredOnRaw, SupportedDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out occurredOn))
            {
                rowErrors.Add(new ProductionCsvRowErrorDto(
                    currentLine,
                    "OccurredOn",
                    $"Ngày phát sinh '{occurredOnRaw}' không hợp lệ (hỗ trợ yyyy-MM-dd hoặc dd/MM/yyyy)."));
                rowValid = false;
            }
            else if (contract is not null && (occurredOn < contract.EffectiveFrom || occurredOn > contract.EffectiveTo))
            {
                rowErrors.Add(new ProductionCsvRowErrorDto(
                    currentLine,
                    "OccurredOn",
                    $"Ngày phát sinh {occurredOn:yyyy-MM-dd} nằm ngoài hiệu lực hợp đồng '{contract.Code}' ({contract.EffectiveFrom:yyyy-MM-dd} đến {contract.EffectiveTo:yyyy-MM-dd})."));
                rowValid = false;
            }

            // 3. Kiểm tra kỳ đã chốt (Closed / IsLocked)
            if (contract is not null && occurredOn != default)
            {
                var closedPeriod = closedPeriods.FirstOrDefault(p =>
                    p.ContractId == contract.Id && p.FromDate <= occurredOn && occurredOn <= p.ToDate);
                if (closedPeriod is not null)
                {
                    rowErrors.Add(new ProductionCsvRowErrorDto(
                        currentLine,
                        "OccurredOn",
                        $"Ngày phát sinh {occurredOn:yyyy-MM-dd} thuộc kỳ đã chốt '{closedPeriod.PeriodCode}' ({closedPeriod.FromDate:yyyy-MM-dd} - {closedPeriod.ToDate:yyyy-MM-dd}), không được nhập sản lượng."));
                    rowValid = false;
                }
            }

            // 4. Số lượng
            decimal quantity = 0m;
            if (string.IsNullOrWhiteSpace(quantityRaw) ||
                !decimal.TryParse(quantityRaw, NumberStyles.Number, CultureInfo.InvariantCulture, out quantity))
            {
                rowErrors.Add(new ProductionCsvRowErrorDto(
                    currentLine,
                    "Quantity",
                    $"Số lượng '{quantityRaw}' không phải số hợp lệ (dùng dấu chấm '.' cho phần thập phân)."));
                rowValid = false;
            }
            else if (quantity < 0m || quantity > 99999999999999.9999m || decimal.Round(quantity, 4) != quantity)
            {
                rowErrors.Add(new ProductionCsvRowErrorDto(
                    currentLine,
                    "Quantity",
                    "Số lượng phải không âm, tối đa 14 chữ số nguyên và 4 chữ số thập phân."));
                rowValid = false;
            }

            // 5. Dịch vụ
            Modules.Pricing.Entities.ServiceCatalogItem? service = null;
            if (string.IsNullOrWhiteSpace(serviceRaw))
            {
                rowErrors.Add(new ProductionCsvRowErrorDto(currentLine, "ServiceCode", "Mã dịch vụ không được để trống."));
                rowValid = false;
            }
            else if (Guid.TryParse(serviceRaw, out var svcId) && servicesById.TryGetValue(svcId, out var svcById))
            {
                service = svcById;
            }
            else if (servicesByCode.TryGetValue(serviceRaw, out var svcByCode))
            {
                service = svcByCode;
            }
            else
            {
                rowErrors.Add(new ProductionCsvRowErrorDto(currentLine, "ServiceCode", $"Không tìm thấy dịch vụ '{serviceRaw}'."));
                rowValid = false;
            }

            // 6. Đơn vị tính
            Modules.Pricing.Entities.UnitOfMeasure? unit = null;
            if (string.IsNullOrWhiteSpace(unitRaw))
            {
                rowErrors.Add(new ProductionCsvRowErrorDto(currentLine, "UnitCode", "Đơn vị tính không được để trống."));
                rowValid = false;
            }
            else
            {
                unit = ResolveUnit(allUnits, unitRaw);
                if (unit is null)
                {
                    rowErrors.Add(new ProductionCsvRowErrorDto(currentLine, "UnitCode", $"Không tìm thấy đơn vị tính '{unitRaw}'."));
                    rowValid = false;
                }
            }

            // 7. Dịch vụ & đơn vị phải nằm trong bảng giá của hợp đồng
            if (contract is not null && service is not null && unit is not null)
            {
                var matchedById = priceItemKeysById.Contains((contract.Id, service.Id, unit.Id));
                var matchedByCode =
                    priceItemKeysByCode.Contains((contract.Id, service.Code.Trim().ToUpperInvariant(), unit.Code.Trim().ToUpperInvariant()))
                    || priceItemKeysByCode.Contains((contract.Id, service.Code.Trim().ToUpperInvariant(), unit.Name.Trim().ToUpperInvariant()));

                if (!matchedById && !matchedByCode)
                {
                    rowErrors.Add(new ProductionCsvRowErrorDto(
                        currentLine,
                        "ServiceCode",
                        $"Dịch vụ '{service.Code}' với đơn vị '{unit.Code}' chưa có trong bảng giá của hợp đồng '{contract.Code}'."));
                    rowValid = false;
                }
            }

            // 8. Ghi chú
            if (noteRaw.Length > 1000)
            {
                rowErrors.Add(new ProductionCsvRowErrorDto(currentLine, "Note", "Ghi chú tối đa 1000 ký tự."));
                rowValid = false;
            }

            if (!rowValid)
            {
                continue;
            }

            pendingRecords.Add(new ProductionRecord
            {
                ContractId = contract!.Id,
                CustomerId = contract.CustomerId,
                ServiceCatalogItemId = service!.Id,
                ServiceCode = service.Code,
                UnitOfMeasureId = unit!.Id,
                Unit = unit.Code,
                OccurredOn = occurredOn,
                Quantity = quantity,
                Source = "CSV",
                Note = noteRaw,
                CreatedBy = actorId
            });
        }

        // All-or-nothing: có bất kỳ lỗi nào ở bất kỳ dòng nào thì không nhập dòng nào
        if (rowErrors.Count > 0)
        {
            var errorMap = rowErrors
                .GroupBy(e => $"line_{e.LineNumber}")
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(e => $"Dòng {e.LineNumber} ({e.Field}): {e.Message}").ToArray());

            throw new ValidationAppException(
                errorMap,
                $"File CSV có {rowErrors.Count} lỗi ở {errorMap.Count} dòng. Không có dữ liệu nào được nhập.");
        }

        // Kiểm tra thêm với IProductionPeriodGuard (adapter TASK-81 nếu đã cấu hình)
        var locations = pendingRecords
            .Select(r => new ProductionLocation(r.ContractId, r.OccurredOn))
            .Distinct()
            .ToArray();

        IAsyncDisposable? lease = null;
        try
        {
            lease = await periods.AcquireWritableAsync(locations, ct);
        }
        catch (ConflictException ex) when (ex.Message.Contains("PRODUCTION_PERIOD_DEPENDENCY_NOT_READY", StringComparison.Ordinal))
        {
            // Khi chưa cấu hình adapter TASK-81, đã kiểm tra trực tiếp bảng production_periods ở trên.
        }

        await using (lease)
        {
            if (db.Database.IsRelational())
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                db.Records.AddRange(pendingRecords);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            else
            {
                db.Records.AddRange(pendingRecords);
                await db.SaveChangesAsync(ct);
            }
        }

        var dtos = pendingRecords
            .Select(x => new ProductionRecordDto(
                x.Id,
                x.ContractId,
                x.ServiceCatalogItemId,
                x.ServiceCode,
                x.UnitOfMeasureId,
                x.Unit,
                x.OccurredOn,
                x.Quantity,
                x.Note))
            .ToArray();

        return new ImportProductionCsvResultDto(dataLines.Count, dtos.Length, dtos);
    }

    private async Task<List<ProductionPeriod>> LoadClosedPeriodsAsync(CancellationToken ct)
    {
        try
        {
            return await db.Periods
                .AsNoTracking()
                .Where(p => p.Status == BillingPeriodStatus.Closed || p.IsLocked)
                .ToListAsync(ct);
        }
        catch (DbException ex) when (ex.SqlState is "42P01" or "3F000")
        {
            // Bảng production.billing_periods chưa được migrate trên DB hiện tại;
            // việc chặn kỳ đã chốt sẽ do IProductionPeriodGuard đảm nhiệm.
            return [];
        }
    }

    private async Task AuthorizeAsync(Guid actorId, CancellationToken ct)
    {
        var allowed = await identity.Users.AnyAsync(u =>
            u.Id == actorId
            && u.IsActive
            && u.Department != null
            && u.Department.IsActive
            && u.Department.Code == "KT"
            && u.UserRoles.Any(ur => ur.Role!.RolePermissions.Any(rp => rp.Permission!.Code == "production.manage")), ct);

        if (!allowed)
        {
            throw new ForbiddenException("Chỉ phòng Khai thác có quyền production.manage được thao tác nhập sản lượng CSV.");
        }
    }

    private DateOnly GetHoChiMinhToday()
    {
        try
        {
            return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(
                clock.GetUtcNow(),
                TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh")).DateTime);
        }
        catch (TimeZoneNotFoundException)
        {
            return DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime.AddHours(7));
        }
    }

    private static Modules.Pricing.Entities.UnitOfMeasure? ResolveUnit(
        List<Modules.Pricing.Entities.UnitOfMeasure> allUnits,
        string raw)
    {
        if (Guid.TryParse(raw, out var unitId))
        {
            return allUnits.FirstOrDefault(u => u.Id == unitId);
        }

        return allUnits.FirstOrDefault(u =>
            string.Equals(u.Code, raw, StringComparison.OrdinalIgnoreCase)
            || string.Equals(u.Name, raw, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(u.Symbol) && string.Equals(u.Symbol, raw, StringComparison.OrdinalIgnoreCase)));
    }

    private static char DetectDelimiter(string headerLine)
    {
        var commaCount = headerLine.Count(c => c == ',');
        var semicolonCount = headerLine.Count(c => c == ';');
        return semicolonCount > commaCount ? ';' : ',';
    }

    private static void ValidateHeader(List<string> headers, int headerLineNumber)
    {
        if (headers.Count < 5 || headers.Count > 6)
        {
            throw new ValidationAppException(
                $"line_{headerLineNumber}",
                $"Dòng {headerLineNumber}: Tiêu đề CSV không đúng mẫu. Yêu cầu các cột: {string.Join(", ", ExpectedHeaders)}.");
        }

        for (var i = 0; i < 5; i++)
        {
            if (!string.Equals(headers[i].Trim(), ExpectedHeaders[i], StringComparison.OrdinalIgnoreCase))
            {
                throw new ValidationAppException(
                    $"line_{headerLineNumber}",
                    $"Dòng {headerLineNumber}: Cột thứ {i + 1} phải là '{ExpectedHeaders[i]}' (nhận được '{headers[i].Trim()}').");
            }
        }
    }

    private static List<string> ParseCsvLine(string line, char delimiter)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(ch);
                }
            }
            else
            {
                if (ch == '"')
                {
                    if (current.Length > 0)
                    {
                        throw new FormatException("Dấu ngoặc kép xuất hiện giữa trường không được bao ngoặc.");
                    }
                    inQuotes = true;
                }
                else if (ch == delimiter)
                {
                    fields.Add(current.ToString());
                    current.Clear();
                }
                else
                {
                    current.Append(ch);
                }
            }
        }

        if (inQuotes)
        {
            throw new FormatException("Thiếu dấu ngoặc kép đóng.");
        }

        fields.Add(current.ToString());
        return fields;
    }
}
