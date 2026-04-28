using APBD_task06.DTOs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace APBD_task06.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class AppointmentsController : ControllerBase
    {
        private readonly string _connectionString;

        public AppointmentsController(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                                ?? throw new InvalidOperationException(
                                    "Missing 'DefaultConnection' in appsettings.json.");
        }
        
        
        
        [HttpGet]
        public async Task<IActionResult> GetAppointments(
            [FromQuery] string? status,
            [FromQuery] string? patientLastName)
        {
            const string sql = """
                               SELECT
                                   a.IdAppointment,
                                   a.AppointmentDate,
                                   a.Status,
                                   a.Reason,
                                   p.FirstName + N' ' + p.LastName AS PatientFullName,
                                   p.Email AS PatientEmail
                               FROM dbo.Appointments a
                               JOIN dbo.Patients p ON p.IdPatient = a.IdPatient
                               WHERE (@Status IS NULL OR a.Status = @Status)
                                 AND (@PatientLastName IS NULL OR p.LastName = @PatientLastName)
                               ORDER BY a.AppointmentDate;
                               """;
    
            await using var connection = new SqlConnection(_connectionString);
            await using var command = new SqlCommand(sql, connection);
    
            command.Parameters.AddWithValue("@Status", (object?)status ?? DBNull.Value);
            command.Parameters.AddWithValue("@PatientLastName", (object?)patientLastName ?? DBNull.Value);
    
            await connection.OpenAsync();
    
            var results = new List<AppointmentListDtos>();
    
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                results.Add(new AppointmentListDtos
                    {
                        IdAppointment = reader.GetInt32(0),
                        AppointmentDate = reader.GetDateTime(1),
                        Status = reader.GetString(2),
                        Reason = reader.GetString(3),
                        PatientFullName = reader.GetString(4),
                        PatientEmail = reader.GetString(5),
                    }
                );
            }
    
            return Ok(results);
        }

        [HttpGet("{idAppointment:int}")]
        public async Task<IActionResult> GetAppointment(int idAppointment)
        {
            const string sql = """
                               SELECT
                                   a.IdAppointment,
                                   a.AppointmentDate,
                                   a.Status,
                                   a.Reason,
                                   a.InternalNotes,
                                   a.CreatedAt,
                                   p.FirstName + N' ' + p.LastName AS PatientFullName,
                                   p.Email                         AS PatientEmail,
                                   p.PhoneNumber                   AS PatientPhone,
                                   d.FirstName + N' ' + d.LastName AS DoctorFullName,
                                   d.LicenseNumber                 AS DoctorLicenseNumber,
                                   s.Name                          AS Specialization
                               FROM dbo.Appointments a
                               JOIN dbo.Patients        p ON p.IdPatient       = a.IdPatient
                               JOIN dbo.Doctors         d ON d.IdDoctor        = a.IdDoctor
                               JOIN dbo.Specializations s ON s.IdSpecialization = d.IdSpecialization
                               WHERE a.IdAppointment = @IdAppointment;
                               """;

            await using var connection = new SqlConnection(_connectionString);
            await using var command = new SqlCommand(sql, connection);

            command.Parameters.AddWithValue("@IdAppointment", idAppointment);

            await connection.OpenAsync();

            await using var reader = await command.ExecuteReaderAsync();

            if (!await reader.ReadAsync())
                return NotFound(new ErrorResponseDto { Message = $"Appointment {idAppointment} not found." });

            var dto = new AppointmentListDtos()
            {
                IdAppointment = reader.GetInt32(0),
                AppointmentDate = reader.GetDateTime(1),
                Status = reader.GetString(2),
                Reason = reader.GetString(3),
                InternalNotes = reader.IsDBNull(4) ? null : reader.GetString(4),
                CreatedAt = reader.GetDateTime(5),
                PatientFullName = reader.GetString(6),
                PatientEmail = reader.GetString(7),
                PatientPhone = reader.GetString(8),
                DoctorFullName = reader.GetString(9),
                DoctorLicenseNumber = reader.GetString(10),
                Specialization = reader.GetString(11),
            };

            return Ok(dto);
        }

        [HttpPost]
        public async Task<IActionResult> CreateAppointment([FromBody] CreateAppRequestDto dto)
        {
            // --- basic input validation ---
            if (string.IsNullOrWhiteSpace(dto.Reason))
                return BadRequest(new ErrorResponseDto { Message = "Reason cannot be empty." });

            if (dto.Reason.Length > 250)
                return BadRequest(new ErrorResponseDto { Message = "Reason cannot exceed 250 characters." });

            if (dto.AppointmentDate <= DateTime.UtcNow)
                return BadRequest(new ErrorResponseDto { Message = "Appointment date cannot be in the past." });

            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync();


            const string patientSql =
                "SELECT COUNT(1) FROM dbo.Patients WHERE IdPatient = @IdPatient AND IsActive = 1;";
            await using (var cmd = new SqlCommand(patientSql, connection))
            {
                cmd.Parameters.AddWithValue("@IdPatient", dto.IdPatient);
                var count = (int)await cmd.ExecuteScalarAsync()!;
                if (count == 0)
                    return BadRequest(new ErrorResponseDto { Message = "Patient does not exist or is inactive." });
            }


            const string doctorSql = "SELECT COUNT(1) FROM dbo.Doctors WHERE IdDoctor = @IdDoctor AND IsActive = 1;";
            await using (var cmd = new SqlCommand(doctorSql, connection))
            {
                cmd.Parameters.AddWithValue("@IdDoctor", dto.IdDoctor);
                var count = (int)await cmd.ExecuteScalarAsync()!;
                if (count == 0)
                    return BadRequest(new ErrorResponseDto { Message = "Doctor does not exist or is inactive." });
            }


            const string conflictSql = """
                                       SELECT COUNT(1)
                                       FROM dbo.Appointments
                                       WHERE IdDoctor        = @IdDoctor
                                         AND AppointmentDate = @AppointmentDate
                                         AND Status          = N'Scheduled';
                                       """;
            await using (var cmd = new SqlCommand(conflictSql, connection))
            {
                cmd.Parameters.AddWithValue("@IdDoctor", dto.IdDoctor);
                cmd.Parameters.AddWithValue("@AppointmentDate", dto.AppointmentDate);
                var count = (int)await cmd.ExecuteScalarAsync()!;
                if (count > 0)
                    return Conflict(new ErrorResponseDto
                        { Message = "Doctor already has a scheduled appointment at that time." });
            }


            const string insertSql = """
                                     INSERT INTO dbo.Appointments (IdPatient, IdDoctor, AppointmentDate, Status, Reason)
                                     OUTPUT INSERTED.IdAppointment
                                     VALUES (@IdPatient, @IdDoctor, @AppointmentDate, N'Scheduled', @Reason);
                                     """;
            await using (var cmd = new SqlCommand(insertSql, connection))
            {
                cmd.Parameters.AddWithValue("@IdPatient", dto.IdPatient);
                cmd.Parameters.AddWithValue("@IdDoctor", dto.IdDoctor);
                cmd.Parameters.AddWithValue("@AppointmentDate", dto.AppointmentDate);
                cmd.Parameters.AddWithValue("@Reason", dto.Reason);

                var newId = (int)await cmd.ExecuteScalarAsync()!;
                return CreatedAtAction(nameof(GetAppointment), new { idAppointment = newId },
                    new { idAppointment = newId });
            }
        }

        [HttpPut("{idAppointment:int}")]
        public async Task<IActionResult> UpdateAppointment(
            int idAppointment,
            [FromBody] UpdateAppRequestDto dto)
        {

            var allowedStatuses = new[] { "Scheduled", "Completed", "Cancelled" };
            if (!allowedStatuses.Contains(dto.Status))
                return BadRequest(new ErrorResponseDto
                    { Message = "Status must be Scheduled, Completed, or Cancelled." });

            if (string.IsNullOrWhiteSpace(dto.Reason))
                return BadRequest(new ErrorResponseDto { Message = "Reason cannot be empty." });

            if (dto.Reason.Length > 250)
                return BadRequest(new ErrorResponseDto { Message = "Reason cannot exceed 250 characters." });

            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync();

            // --- appointment exists, capture current status and date ---
            const string existsSql =
                "SELECT Status, AppointmentDate FROM dbo.Appointments WHERE IdAppointment = @IdAppointment;";
            string currentStatus;
            DateTime currentDate;

            await using (var cmd = new SqlCommand(existsSql, connection))
            {
                cmd.Parameters.AddWithValue("@IdAppointment", idAppointment);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                    return NotFound(new ErrorResponseDto { Message = $"Appointment {idAppointment} not found." });

                currentStatus = reader.GetString(0);
                currentDate = reader.GetDateTime(1);
            }


            if (currentStatus == "Completed" && dto.AppointmentDate != currentDate)
                return BadRequest(new ErrorResponseDto
                    { Message = "Cannot change the date of a completed appointment." });


            const string patientSql =
                "SELECT COUNT(1) FROM dbo.Patients WHERE IdPatient = @IdPatient AND IsActive = 1;";
            await using (var cmd = new SqlCommand(patientSql, connection))
            {
                cmd.Parameters.AddWithValue("@IdPatient", dto.IdPatient);
                var count = (int)await cmd.ExecuteScalarAsync()!;
                if (count == 0)
                    return BadRequest(new ErrorResponseDto { Message = "Patient does not exist or is inactive." });
            }


            const string doctorSql = "SELECT COUNT(1) FROM dbo.Doctors WHERE IdDoctor = @IdDoctor AND IsActive = 1;";
            await using (var cmd = new SqlCommand(doctorSql, connection))
            {
                cmd.Parameters.AddWithValue("@IdDoctor", dto.IdDoctor);
                var count = (int)await cmd.ExecuteScalarAsync()!;
                if (count == 0)
                    return BadRequest(new ErrorResponseDto { Message = "Doctor does not exist or is inactive." });
            }


            const string conflictSql = """
                                       SELECT COUNT(1)
                                       FROM dbo.Appointments
                                       WHERE IdDoctor        = @IdDoctor
                                         AND AppointmentDate = @AppointmentDate
                                         AND Status          = N'Scheduled'
                                         AND IdAppointment  <> @IdAppointment;
                                       """;
            await using (var cmd = new SqlCommand(conflictSql, connection))
            {
                cmd.Parameters.AddWithValue("@IdDoctor", dto.IdDoctor);
                cmd.Parameters.AddWithValue("@AppointmentDate", dto.AppointmentDate);
                cmd.Parameters.AddWithValue("@IdAppointment", idAppointment);
                var count = (int)await cmd.ExecuteScalarAsync()!;
                if (count > 0)
                    return Conflict(new ErrorResponseDto
                        { Message = "Doctor already has a scheduled appointment at that time." });
            }


            const string updateSql = """
                                     UPDATE dbo.Appointments
                                     SET IdPatient       = @IdPatient,
                                         IdDoctor        = @IdDoctor,
                                         AppointmentDate = @AppointmentDate,
                                         Status          = @Status,
                                         Reason          = @Reason,
                                         InternalNotes   = @InternalNotes
                                     WHERE IdAppointment = @IdAppointment;
                                     """;
            await using (var cmd = new SqlCommand(updateSql, connection))
            {
                cmd.Parameters.AddWithValue("@IdPatient", dto.IdPatient);
                cmd.Parameters.AddWithValue("@IdDoctor", dto.IdDoctor);
                cmd.Parameters.AddWithValue("@AppointmentDate", dto.AppointmentDate);
                cmd.Parameters.AddWithValue("@Status", dto.Status);
                cmd.Parameters.AddWithValue("@Reason", dto.Reason);
                cmd.Parameters.AddWithValue("@InternalNotes", (object?)dto.InternalNotes ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@IdAppointment", idAppointment);

                await cmd.ExecuteNonQueryAsync();
            }

            return Ok();
        }

        [HttpDelete("{idAppointment:int}")]
        public async Task<IActionResult> DeleteAppointment(int idAppointment)
        {
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync();

            // --- check exists and get status ---
            const string existsSql = "SELECT Status FROM dbo.Appointments WHERE IdAppointment = @IdAppointment;";
            string currentStatus;

            await using (var cmd = new SqlCommand(existsSql, connection))
            {
                cmd.Parameters.AddWithValue("@IdAppointment", idAppointment);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                    return NotFound(new ErrorResponseDto { Message = $"Appointment {idAppointment} not found." });

                currentStatus = reader.GetString(0);
            }

            // --- block deletion of completed appointments ---
            if (currentStatus == "Completed")
                return Conflict(new ErrorResponseDto { Message = "Cannot delete a completed appointment." });

            // --- delete ---
            const string deleteSql = "DELETE FROM dbo.Appointments WHERE IdAppointment = @IdAppointment;";
            await using (var cmd = new SqlCommand(deleteSql, connection))
            {
                cmd.Parameters.AddWithValue("@IdAppointment", idAppointment);
                await cmd.ExecuteNonQueryAsync();
            }

            return NoContent();
        }
    }
}
