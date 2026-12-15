namespace ClinicBooking.Models;

public class PackageTemplateService
{
    public int PackageTemplateId { get; set; }
    public PackageTemplate? PackageTemplate { get; set; }

    public int ClinicServiceId { get; set; }
    public ClinicService? ClinicService { get; set; }
}
