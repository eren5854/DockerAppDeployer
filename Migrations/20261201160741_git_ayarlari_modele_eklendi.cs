using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DockerAppDeployer.Migrations
{
    /// <inheritdoc />
    public partial class git_ayarlari_modele_eklendi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ComposeFilePath",
                table: "DeployedProjects",
                type: "character varying(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EncryptedGitToken",
                table: "DeployedProjects",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GitReference",
                table: "DeployedProjects",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GitRepoUrl",
                table: "DeployedProjects",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GitUsername",
                table: "DeployedProjects",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsGitProject",
                table: "DeployedProjects",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsPrivateRepo",
                table: "DeployedProjects",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsWebhookEnabled",
                table: "DeployedProjects",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "WebhookToken",
                table: "DeployedProjects",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeployedProjects_WebhookToken",
                table: "DeployedProjects",
                column: "WebhookToken",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DeployedProjects_WebhookToken",
                table: "DeployedProjects");

            migrationBuilder.DropColumn(
                name: "ComposeFilePath",
                table: "DeployedProjects");

            migrationBuilder.DropColumn(
                name: "EncryptedGitToken",
                table: "DeployedProjects");

            migrationBuilder.DropColumn(
                name: "GitReference",
                table: "DeployedProjects");

            migrationBuilder.DropColumn(
                name: "GitRepoUrl",
                table: "DeployedProjects");

            migrationBuilder.DropColumn(
                name: "GitUsername",
                table: "DeployedProjects");

            migrationBuilder.DropColumn(
                name: "IsGitProject",
                table: "DeployedProjects");

            migrationBuilder.DropColumn(
                name: "IsPrivateRepo",
                table: "DeployedProjects");

            migrationBuilder.DropColumn(
                name: "IsWebhookEnabled",
                table: "DeployedProjects");

            migrationBuilder.DropColumn(
                name: "WebhookToken",
                table: "DeployedProjects");
        }
    }
}
