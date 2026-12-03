using DigitalVault.API.Models;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.DTOs.Vaults;
using DigitalVault.BLL.Services.Owner;
using DigitalVault.BLL.Services.Vaults;
using FluentValidation;

namespace DigitalVault.API.Validators;

public sealed class PagingQueryValidator : AbstractValidator<PagingQuery>
{
    public PagingQueryValidator()
    {
        RuleFor(x => x.Page).InclusiveBetween(1, PagingRules.MaxPage);
        RuleFor(x => x.PageSize).InclusiveBetween(1, PagingRules.MaxPageSize);
    }
}

public sealed class VaultListQueryValidator : AbstractValidator<VaultListQuery>
{
    public VaultListQueryValidator()
    {
        RuleFor(x => x.Page).InclusiveBetween(1, PagingRules.MaxPage);
        RuleFor(x => x.PageSize).InclusiveBetween(1, PagingRules.MaxPageSize);
        RuleFor(x => x.Status).MaximumLength(20);
    }
}

public sealed class CreateVaultRequestValidator : AbstractValidator<CreateVaultRequest>
{
    public CreateVaultRequestValidator()
    {
        RuleFor(x => x.Name).Custom((name, c) => AddIfError(c, VaultRules.NameError(name)));
        RuleFor(x => x.Description).Custom((d, c) => AddIfError(c, VaultRules.DescriptionError(d)));
    }

    internal static void AddIfError<T>(ValidationContext<T> context, string? error)
    {
        if (error is not null)
        {
            context.AddFailure(error);
        }
    }
}

public sealed class UpdateVaultRequestValidator : AbstractValidator<UpdateVaultRequest>
{
    public UpdateVaultRequestValidator()
    {
        RuleFor(x => x.Name).Custom((name, c) => CreateVaultRequestValidator.AddIfError(c, VaultRules.NameError(name)));
        RuleFor(x => x.Description).Custom((d, c) => CreateVaultRequestValidator.AddIfError(c, VaultRules.DescriptionError(d)));
        RuleFor(x => x.Version).NotEmpty();
    }
}

public sealed class AllocationRequestValidator : AbstractValidator<AllocationRequest>
{
    public AllocationRequestValidator()
    {
        RuleFor(x => x.Email).Custom((e, c) => CreateVaultRequestValidator.AddIfError(c, AllocationRules.EmailError(e)));
        RuleFor(x => x.Percentage).Custom((p, c) => CreateVaultRequestValidator.AddIfError(c, AllocationRules.PercentageError(p)));
    }
}

public sealed class UpdateAllocationRequestValidator : AbstractValidator<UpdateAllocationRequest>
{
    public UpdateAllocationRequestValidator()
    {
        RuleFor(x => x.Percentage).Custom((p, c) => CreateVaultRequestValidator.AddIfError(c, AllocationRules.PercentageError(p)));
        RuleFor(x => x.Version).NotEmpty();
    }
}

public sealed class CreateAssetRequestValidator : AbstractValidator<CreateAssetRequest>
{
    public CreateAssetRequestValidator()
    {
        RuleFor(x => x.Name).Custom((v, c) => CreateVaultRequestValidator.AddIfError(c, AssetRules.NameError(v)));
        RuleFor(x => x.Category).Custom((v, c) => CreateVaultRequestValidator.AddIfError(c, AssetRules.CategoryError(v)));
        RuleFor(x => x.Description).Custom((v, c) => CreateVaultRequestValidator.AddIfError(c, AssetRules.DescriptionError(v)));
        RuleFor(x => x.Secret).Custom((secret, c) =>
        {
            foreach (var error in AssetRules.SecretErrors(secret))
            {
                c.AddFailure(error);
            }
        });
        RuleFor(x => x.Beneficiaries).Must(b => b is null || b.Count <= AssetRules.MaxBeneficiariesPerRequest)
            .WithMessage($"At most {AssetRules.MaxBeneficiariesPerRequest} beneficiaries can be added at once.");
        RuleForEach(x => x.Beneficiaries).NotNull().SetValidator(new AllocationRequestValidator());
        RuleFor(x => x.Beneficiaries).Must(b => b is null || b.Where(i => i is not null)
                .Select(i => EmailNormalizer.Normalize(i.Email)).Distinct().Count() == b.Count(i => i is not null))
            .WithMessage("Each beneficiary email can appear only once.");
    }
}

public sealed class UpdateAssetRequestValidator : AbstractValidator<UpdateAssetRequest>
{
    public UpdateAssetRequestValidator()
    {
        RuleFor(x => x.Name).Custom((v, c) => CreateVaultRequestValidator.AddIfError(c, AssetRules.NameError(v)));
        RuleFor(x => x.Category).Custom((v, c) => CreateVaultRequestValidator.AddIfError(c, AssetRules.CategoryError(v)));
        RuleFor(x => x.Description).Custom((v, c) => CreateVaultRequestValidator.AddIfError(c, AssetRules.DescriptionError(v)));
        RuleFor(x => x.Secret).Custom((secret, c) =>
        {
            foreach (var error in AssetRules.SecretErrors(secret))
            {
                c.AddFailure(error);
            }
        });
        RuleFor(x => x.Version).NotEmpty();
    }
}

public sealed class UpdateHandoverInstructionsRequestValidator : AbstractValidator<UpdateHandoverInstructionsRequest>
{
    public UpdateHandoverInstructionsRequestValidator()
    {
        RuleFor(x => x.Instructions).Custom((v, c) => CreateVaultRequestValidator.AddIfError(c, HandoverInstructionRules.InstructionsError(v)));
        RuleFor(x => x.Version).NotEmpty();
    }
}

public sealed class UploadDocumentFormValidator : AbstractValidator<UploadDocumentForm>
{
    public UploadDocumentFormValidator()
    {
        RuleFor(x => x.File).Custom((file, c) =>
        {
            if (file is null)
            {
                c.AddFailure("A file is required.");
            }
            else if (file.Length == 0)
            {
                c.AddFailure("The file is empty.");
            }
        });
        RuleFor(x => x.DocumentType).Custom((v, c) => CreateVaultRequestValidator.AddIfError(c, DocumentRules.DocumentTypeError(v)));
    }
}
