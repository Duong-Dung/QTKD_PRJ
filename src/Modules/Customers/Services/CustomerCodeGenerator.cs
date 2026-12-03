using Microsoft.EntityFrameworkCore;
using Qtkd.Modules.Customers.Persistence;

namespace Qtkd.Modules.Customers.Services;

public class CustomerCodeGenerator : ICustomerCodeGenerator
{
    private readonly CustomersDbContext _dbContext;

    public CustomerCodeGenerator(CustomersDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<string> GenerateCodeAsync(CancellationToken ct = default)
    {
        var year = DateTime.UtcNow.Year;
        var prefix = $"KH-{year}-";

        var existingCodes = await _dbContext.Customers
            .AsNoTracking()
            .Where(c => c.Code.StartsWith(prefix))
            .Select(c => c.Code)
            .ToListAsync(ct);

        var maxSeq = 0;
        foreach (var code in existingCodes)
        {
            if (code.Length <= prefix.Length)
            {
                continue;
            }

            var suffix = code[prefix.Length..];
            if (int.TryParse(suffix, out var seq) && seq > maxSeq)
            {
                maxSeq = seq;
            }
        }

        var nextSeq = maxSeq + 1;
        var generatedCode = $"{prefix}{nextSeq:D4}";

        while (existingCodes.Contains(generatedCode, StringComparer.OrdinalIgnoreCase))
        {
            nextSeq++;
            generatedCode = $"{prefix}{nextSeq:D4}";
        }

        return generatedCode;
    }
}
