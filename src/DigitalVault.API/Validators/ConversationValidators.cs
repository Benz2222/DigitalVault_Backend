using DigitalVault.API.Models;
using FluentValidation;

namespace DigitalVault.API.Validators;

public sealed class SendTextMessageBodyValidator : AbstractValidator<SendTextMessageBody>
{
    public SendTextMessageBodyValidator()
    {
        RuleFor(x => x.Content).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(c => c!.Trim().Length > 0).WithMessage("Message content must not be empty.")
            .MaximumLength(4000);
    }
}

public sealed class SendConversationMessageFormValidator : AbstractValidator<SendConversationMessageForm>
{
    public SendConversationMessageFormValidator()
    {
        RuleFor(x => x.Content).MaximumLength(4000);
        RuleFor(x => x)
            .Must(x => !string.IsNullOrWhiteSpace(x.Content) || x.File is not null)
            .WithName("message")
            .WithMessage("Message content or a file attachment is required.");
    }
}
