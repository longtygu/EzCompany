using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EzCompany.Core.Data.Migrations.App;

[DbContext(typeof(AppDbContext))]
[Migration("20261130000001_AddChatMessageCompositeIndex")]
public partial class AddChatMessageCompositeIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_ChatMessages_ConversationId_SentAtUtc",
            table: "ChatMessages",
            columns: ["ConversationId", "SentAtUtc"]);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_ChatMessages_ConversationId_SentAtUtc",
            table: "ChatMessages");
    }
}
