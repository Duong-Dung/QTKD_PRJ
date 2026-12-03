namespace Qtkd.Modules.Customers.Services;

public interface ICustomerCodeGenerator
{
    /// <summary>
    /// Sinh mã khách hàng theo quy tắc KH-{YYYY}-{NNNN} (năm hiện tại + sequence 4 chữ số).
    /// </summary>
    Task<string> GenerateCodeAsync(CancellationToken ct = default);
}
