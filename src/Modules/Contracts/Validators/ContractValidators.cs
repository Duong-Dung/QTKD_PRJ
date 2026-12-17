using FluentValidation;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;

namespace Qtkd.Modules.Contracts.Validators;

internal static class ContractValidationRules
{
    public static void ApplyCoreContractRules<T>(
        AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, string>> titleExpr,
        System.Linq.Expressions.Expression<Func<T, DateOnly>> effectiveFromExpr,
        Func<T, DateOnly> effectiveFromGetter,
        System.Linq.Expressions.Expression<Func<T, DateOnly>> effectiveToExpr,
        Func<T, DateOnly> effectiveToGetter,
        System.Linq.Expressions.Expression<Func<T, decimal>> contractValueExpr,
        System.Linq.Expressions.Expression<Func<T, string>> currencyExpr,
        System.Linq.Expressions.Expression<Func<T, string?>> paymentTermsExpr,
        Func<T, string?> paymentTermsGetter,
        System.Linq.Expressions.Expression<Func<T, string?>> serviceTermsExpr,
        Func<T, string?> serviceTermsGetter)
    {
        validator.RuleFor(titleExpr)
            .NotEmpty().WithMessage("Tiêu đề hợp đồng không được để trống.")
            .MaximumLength(250).WithMessage("Tiêu đề hợp đồng không được vượt quá 250 ký tự.");

        validator.RuleFor(effectiveFromExpr)
            .NotEmpty().WithMessage("Ngày bắt đầu hiệu lực không được để trống.");

        validator.RuleFor(effectiveToExpr)
            .NotEmpty().WithMessage("Ngày kết thúc hiệu lực không được để trống.")
            .Must((req, to) => to > effectiveFromGetter(req))
            .WithMessage("Ngày kết thúc hiệu lực (EffectiveTo) phải lớn hơn ngày bắt đầu hiệu lực (EffectiveFrom).")
            .When(req => effectiveFromGetter(req) != default && effectiveToGetter(req) != default);

        validator.RuleFor(contractValueExpr)
            .GreaterThanOrEqualTo(0).WithMessage("Giá trị hợp đồng phải lớn hơn hoặc bằng 0.");

        validator.RuleFor(currencyExpr)
            .NotEmpty().WithMessage("Đơn vị tiền tệ không được để trống.")
            .Must(c => !string.IsNullOrWhiteSpace(c) && c.Trim().Length == 3)
            .WithMessage("Đơn vị tiền tệ phải gồm đúng 3 ký tự (VD: VND, USD).");

        validator.RuleFor(paymentTermsExpr)
            .MaximumLength(1000).WithMessage("Điều khoản thanh toán không được vượt quá 1000 ký tự.")
            .When(req => !string.IsNullOrWhiteSpace(paymentTermsGetter(req)));

        validator.RuleFor(serviceTermsExpr)
            .MaximumLength(2000).WithMessage("Điều khoản dịch vụ không được vượt quá 2000 ký tự.")
            .When(req => !string.IsNullOrWhiteSpace(serviceTermsGetter(req)));
    }
}

internal static class AddendumValidationRules
{
    public static void ApplyCoreAddendumRules<T>(
        AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, AddendumChangeType>> changeTypeExpr,
        Func<T, AddendumChangeType> changeTypeGetter,
        System.Linq.Expressions.Expression<Func<T, string?>> descriptionExpr,
        Func<T, string?> descriptionGetter,
        System.Linq.Expressions.Expression<Func<T, DateOnly>> effectiveFromExpr,
        Func<T, DateOnly> effectiveFromGetter,
        System.Linq.Expressions.Expression<Func<T, DateOnly?>> newEffectiveToExpr,
        Func<T, DateOnly?> newEffectiveToGetter,
        System.Linq.Expressions.Expression<Func<T, string?>> newPaymentTermsExpr,
        Func<T, string?> newPaymentTermsGetter)
    {
        validator.RuleFor(changeTypeExpr)
            .IsInEnum().WithMessage("Loại điều chỉnh phụ lục không hợp lệ.");

        validator.RuleFor(effectiveFromExpr)
            .NotEmpty().WithMessage("Ngày bắt đầu hiệu lực phụ lục không được để trống.");

        validator.RuleFor(descriptionExpr)
            .NotEmpty().WithMessage("Nội dung điều chỉnh là bắt buộc đối với phụ lục đổi đơn giá hoặc bổ sung dịch vụ.")
            .When(req => changeTypeGetter(req) is AddendumChangeType.PriceChange or AddendumChangeType.AddService);

        validator.RuleFor(descriptionExpr)
            .MaximumLength(1000).WithMessage("Nội dung điều chỉnh không được vượt quá 1000 ký tự.")
            .When(req => !string.IsNullOrWhiteSpace(descriptionGetter(req)));

        validator.RuleFor(newEffectiveToExpr)
            .NotNull().WithMessage("Ngày kết thúc mới (NewEffectiveTo) là bắt buộc khi gia hạn hợp đồng.")
            .When(req => changeTypeGetter(req) == AddendumChangeType.ExtendTerm);

        validator.RuleFor(newEffectiveToExpr)
            .Null().WithMessage("Không được truyền NewEffectiveTo khi loại phụ lục không phải ExtendTerm.")
            .When(req => changeTypeGetter(req) != AddendumChangeType.ExtendTerm);

        validator.RuleFor(newEffectiveToExpr)
            .Must((req, newEnd) => newEnd!.Value > effectiveFromGetter(req))
            .WithMessage("Ngày kết thúc mới phải lớn hơn ngày bắt đầu hiệu lực phụ lục.")
            .When(req => newEffectiveToGetter(req).HasValue && effectiveFromGetter(req) != default);

        validator.RuleFor(newPaymentTermsExpr)
            .NotEmpty().WithMessage("Điều khoản thanh toán mới là bắt buộc khi thay đổi điều khoản thanh toán.")
            .MaximumLength(1000).WithMessage("Điều khoản thanh toán mới không được vượt quá 1000 ký tự.")
            .When(req => changeTypeGetter(req) == AddendumChangeType.PaymentTerms);

        validator.RuleFor(newPaymentTermsExpr)
            .Must(v => string.IsNullOrWhiteSpace(v))
            .WithMessage("Không được truyền NewPaymentTerms khi loại phụ lục không phải PaymentTerms.")
            .When(req => changeTypeGetter(req) != AddendumChangeType.PaymentTerms);
    }
}

public class CreateContractValidator : AbstractValidator<CreateContractRequest>
{
    public CreateContractValidator()
    {
        RuleFor(x => x.CustomerId)
            .NotEmpty().WithMessage("Mã định danh khách hàng (CustomerId) không được để trống.");

        RuleFor(x => x.Code)
            .MaximumLength(30).WithMessage("Mã hợp đồng không được vượt quá 30 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.Code));

        RuleFor(x => x.ContractType)
            .MaximumLength(100).WithMessage("Loại hợp đồng không được vượt quá 100 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.ContractType));

        ContractValidationRules.ApplyCoreContractRules(
            this,
            x => x.Title,
            x => x.EffectiveFrom,
            x => x.EffectiveFrom,
            x => x.EffectiveTo,
            x => x.EffectiveTo,
            x => x.ContractValue,
            x => x.Currency,
            x => x.PaymentTerms,
            x => x.PaymentTerms,
            x => x.ServiceTerms,
            x => x.ServiceTerms);
    }
}

public class UpdateContractValidator : AbstractValidator<UpdateContractRequest>
{
    public UpdateContractValidator()
    {
        RuleFor(x => x.ContractType)
            .MaximumLength(100).WithMessage("Loại hợp đồng không được vượt quá 100 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.ContractType));

        ContractValidationRules.ApplyCoreContractRules(
            this,
            x => x.Title,
            x => x.EffectiveFrom,
            x => x.EffectiveFrom,
            x => x.EffectiveTo,
            x => x.EffectiveTo,
            x => x.ContractValue,
            x => x.Currency,
            x => x.PaymentTerms,
            x => x.PaymentTerms,
            x => x.ServiceTerms,
            x => x.ServiceTerms);
    }
}

public class CreateAddendumValidator : AbstractValidator<CreateAddendumRequest>
{
    public CreateAddendumValidator()
    {
        AddendumValidationRules.ApplyCoreAddendumRules(
            this,
            x => x.ChangeType,
            x => x.ChangeType,
            x => x.Description,
            x => x.Description,
            x => x.EffectiveFrom,
            x => x.EffectiveFrom,
            x => x.NewEffectiveTo,
            x => x.NewEffectiveTo,
            x => x.NewPaymentTerms,
            x => x.NewPaymentTerms);
    }
}

public class UpdateAddendumValidator : AbstractValidator<UpdateAddendumRequest>
{
    public UpdateAddendumValidator()
    {
        AddendumValidationRules.ApplyCoreAddendumRules(
            this,
            x => x.ChangeType,
            x => x.ChangeType,
            x => x.Description,
            x => x.Description,
            x => x.EffectiveFrom,
            x => x.EffectiveFrom,
            x => x.NewEffectiveTo,
            x => x.NewEffectiveTo,
            x => x.NewPaymentTerms,
            x => x.NewPaymentTerms);
    }
}
