namespace ClinicBooking.Models;

public class ClinicServiceDoctor
{
    public int ClinicServiceId { get; set; }
    public ClinicService? ClinicService { get; set; }

    public int DoctorId { get; set; }
    public Doctor? Doctor { get; set; }
}
