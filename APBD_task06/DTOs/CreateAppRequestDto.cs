namespace APBD_task06.DTOs;

public class CreateAppRequestDto
{
    public int      IdPatient       { get; set; }
    public int      IdDoctor        { get; set; }
    public DateTime AppointmentDate { get; set; }
    public string   Reason          { get; set; } = string.Empty;
}