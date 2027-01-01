using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20270101112738_AddGroupOfferVoting : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "FinalVoteCount",
            schema: "catalogue",
            table: "SellerGroupOffers",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<bool>(
            name: "IsWinningOffer",
            schema: "catalogue",
            table: "SellerGroupOffers",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "IsSingleOfferReview",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "VotingClosesAtUtc",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "VotingFinalisedAtUtc",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "VotingOpenedAtUtc",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "WinningOfferId",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "BuyingGroupOfferVotes",
            schema: "catalogue",
            columns: table => new
            {
                RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OfferId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Accepted = table.Column<bool>(type: "bit", nullable: true),
                CastAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BuyingGroupOfferVotes", x => new { x.RequestId, x.MemberId });
                table.ForeignKey(
                    name: "FK_BuyingGroupOfferVotes_BulkPurchaseRequests_RequestId",
                    column: x => x.RequestId,
                    principalSchema: "catalogue",
                    principalTable: "BulkPurchaseRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BulkPurchaseRequests_VotingClosesAtUtc_Id",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            columns: new[] { "VotingClosesAtUtc", "Id" },
            filter: "[VotingFinalisedAtUtc] IS NULL AND [VotingClosesAtUtc] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_BuyingGroupOfferVotes_MemberId",
            schema: "catalogue",
            table: "BuyingGroupOfferVotes",
            column: "MemberId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BuyingGroupOfferVotes",
            schema: "catalogue");

        migrationBuilder.DropIndex(
            name: "IX_BulkPurchaseRequests_VotingClosesAtUtc_Id",
            schema: "catalogue",
            table: "BulkPurchaseRequests");

        migrationBuilder.DropColumn(
            name: "FinalVoteCount",
            schema: "catalogue",
            table: "SellerGroupOffers");

        migrationBuilder.DropColumn(
            name: "IsWinningOffer",
            schema: "catalogue",
            table: "SellerGroupOffers");

        migrationBuilder.DropColumn(
            name: "IsSingleOfferReview",
            schema: "catalogue",
            table: "BulkPurchaseRequests");

        migrationBuilder.DropColumn(
            name: "VotingClosesAtUtc",
            schema: "catalogue",
            table: "BulkPurchaseRequests");

        migrationBuilder.DropColumn(
            name: "VotingFinalisedAtUtc",
            schema: "catalogue",
            table: "BulkPurchaseRequests");

        migrationBuilder.DropColumn(
            name: "VotingOpenedAtUtc",
            schema: "catalogue",
            table: "BulkPurchaseRequests");

        migrationBuilder.DropColumn(
            name: "WinningOfferId",
            schema: "catalogue",
            table: "BulkPurchaseRequests");
    }
}
