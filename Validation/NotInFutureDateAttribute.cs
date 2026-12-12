using System.ComponentModel.DataAnnotations;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicBooking.Validation;

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class NotInFutureDateAttribute : ValidationAttribute, IClientModelValidator
{
    public NotInFutureDateAttribute()
        : base("Date of birth cannot be in the future.")
    {
    }

    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        if (value is not DateOnly date)
        {
            return ValidationResult.Success;
        }

        var clock = validationContext.GetService(typeof(ClinicClock)) as ClinicClock ?? ClinicClock.Create();
        var error = ClinicValidationService.ValidateDateOfBirth(date, clock);
        return error is null ? ValidationResult.Success : new ValidationResult(error);
    }

    public void AddValidation(ClientModelValidationContext context)
    {
        context.Attributes.TryAdd("data-val", "true");
        context.Attributes.TryAdd("data-val-notinfuture", ErrorMessageString);

        var clock = context.ActionContext.HttpContext.RequestServices.GetService<ClinicClock>();
        if (clock is not null)
        {
            context.Attributes.TryAdd("data-val-notinfuture-max", clock.Today.ToString("yyyy-MM-dd"));
        }
    }
}
