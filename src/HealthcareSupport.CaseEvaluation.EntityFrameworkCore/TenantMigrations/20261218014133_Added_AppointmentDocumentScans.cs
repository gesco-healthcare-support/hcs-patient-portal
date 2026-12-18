using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HealthcareSupport.CaseEvaluation.TenantMigrations
{
    /// <inheritdoc />
    public partial class Added_AppointmentDocumentScans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AppAppointmentDocumentScans",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AppointmentDocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AppointmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StagedFileId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    TargetBlobName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    FileSize = table.Column<long>(type: "bigint", nullable: false),
                    UploadedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    StatusWhenClean = table.Column<int>(type: "int", nullable: false),
                    IsReplacement = table.Column<bool>(type: "bit", nullable: false),
                    ReplacedFileStatus = table.Column<int>(type: "int", nullable: true),
                    IsAdHoc = table.Column<bool>(type: "bit", nullable: false),
                    IsJointDeclaration = table.Column<bool>(type: "bit", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    Signature = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    LastAttemptAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    StuckAlertedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreationTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppAppointmentDocumentScans", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppAppointmentDocumentScans_AppAppointmentDocuments_AppointmentDocumentId",
                        column: x => x.AppointmentDocumentId,
                        principalTable: "AppAppointmentDocuments",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppAppointmentDocumentScans_AppointmentDocumentId",
                table: "AppAppointmentDocumentScans",
                column: "AppointmentDocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_AppAppointmentDocumentScans_State_CreationTime",
                table: "AppAppointmentDocumentScans",
                columns: new[] { "State", "CreationTime" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppAppointmentDocumentScans");
        }
    }
}
