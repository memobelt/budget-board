using System.Text.Json;
using BudgetBoard.Database.Data;
using BudgetBoard.Database.Models;
using BudgetBoard.Service;
using BudgetBoard.Service.Helpers;
using BudgetBoard.Service.Interfaces;
using BudgetBoard.Service.Models.Widgets.NetWorthWidget;
using BudgetBoard.Service.Resources;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;

namespace BudgetBoard.IntegrationTests;

[Collection("IntegrationTests")]
public class NetWorthWidgetConcurrentEditTests
{
    private const string OtherLineName = "Added by the other edit";

    [Theory]
    [InlineData("CreateLine")]
    [InlineData("UpdateLine")]
    [InlineData("DeleteLine")]
    [InlineData("ReorderLines")]
    [InlineData("CreateCategory")]
    [InlineData("UpdateCategory")]
    [InlineData("DeleteCategory")]
    [InlineData("CreateGroup")]
    [InlineData("ReorderGroups")]
    public async Task Edit_WhenAnotherEditFinishesFirst_ShouldKeepTheOtherChange(string operation)
    {
        // Arrange
        var helper = new TestHelper();
        var widgetSettings = new WidgetSettings
        {
            WidgetType = "NetWorth",
            Configuration = JsonSerializer.Serialize(
                WidgetSettingsHelpers.DefaultNetWorthWidgetConfiguration
            ),
            UserID = helper.demoUser.Id,
        };
        helper.UserDataContext.WidgetSettings.Add(widgetSettings);
        await helper.UserDataContext.SaveChangesAsync();

        // Act
        Task edit;
        using (await NetWorthWidgetConfigurationLock.AcquireLockAsync(widgetSettings.ID))
        {
            // This one has to wait, because the other edit still holds the lock.
            edit = RunEditAsync(operation, helper.CreateContext(), widgetSettings);
            edit.IsCompleted.Should().BeFalse();

            await AddLineToSecondGroupAsync(helper.CreateContext(), widgetSettings.ID);
        }
        await edit;

        // Assert
        ReadConfiguration(helper.CreateContext(), widgetSettings.ID)
            .Groups.SelectMany(g => g.Lines)
            .Should()
            .ContainSingle(l => l.Name == OtherLineName);
    }

    private static Task RunEditAsync(
        string operation,
        UserDataContext userDataContext,
        WidgetSettings widgetSettings
    )
    {
        var lineService = new NetWorthWidgetLineService(
            Mock.Of<ILogger<INetWorthWidgetLineService>>(),
            userDataContext,
            TestHelper.CreateMockLocalizer<ResponseStrings>(),
            TestHelper.CreateMockLocalizer<LogStrings>()
        );
        var categoryService = new NetWorthWidgetCategoryService(
            Mock.Of<ILogger<INetWorthWidgetCategoryService>>(),
            userDataContext,
            TestHelper.CreateMockLocalizer<ResponseStrings>(),
            TestHelper.CreateMockLocalizer<LogStrings>()
        );
        var groupService = new NetWorthWidgetGroupService(
            Mock.Of<ILogger<INetWorthWidgetGroupService>>(),
            userDataContext,
            TestHelper.CreateMockLocalizer<ResponseStrings>(),
            TestHelper.CreateMockLocalizer<LogStrings>()
        );

        var userId = widgetSettings.UserID;
        var widgetId = widgetSettings.ID;
        var configuration = JsonSerializer.Deserialize<NetWorthWidgetConfiguration>(
            widgetSettings.Configuration!
        )!;
        var group = configuration.Groups.First();
        var line = group.Lines.First();
        var category = line.Categories.First();

        return operation switch
        {
            "CreateLine" => lineService.CreateNetWorthWidgetLineAsync(
                userId,
                new NetWorthWidgetLineCreateRequest { Name = "New", WidgetSettingsId = widgetId }
            ),
            "UpdateLine" => lineService.UpdateNetWorthWidgetLineAsync(
                userId,
                new NetWorthWidgetLineUpdateRequest
                {
                    LineId = line.ID,
                    Name = "Renamed",
                    WidgetSettingsId = widgetId,
                }
            ),
            "DeleteLine" => lineService.DeleteNetWorthWidgetLineAsync(userId, widgetId, line.ID),
            "ReorderLines" => lineService.ReorderNetWorthWidgetLinesAsync(
                userId,
                new NetWorthWidgetLineReorderRequest
                {
                    WidgetSettingsId = widgetId,
                    GroupId = group.ID,
                    OrderedLineIds = [.. group.Lines.Select(l => l.ID).Reverse()],
                }
            ),
            "CreateCategory" => categoryService.CreateNetWorthWidgetCategoryAsync(
                userId,
                new NetWorthWidgetCategoryCreateRequest
                {
                    Value = "Cash",
                    Type = "Account",
                    Subtype = "Category",
                    LineId = line.ID,
                    WidgetSettingsId = widgetId,
                }
            ),
            "UpdateCategory" => categoryService.UpdateNetWorthWidgetCategoryAsync(
                userId,
                new NetWorthWidgetCategoryUpdateRequest
                {
                    Id = category.ID,
                    Value = "Cash",
                    Type = "Account",
                    Subtype = "Category",
                    LineId = line.ID,
                    WidgetSettingsId = widgetId,
                }
            ),
            "DeleteCategory" => categoryService.DeleteNetWorthWidgetCategoryAsync(
                userId,
                widgetId,
                line.ID,
                category.ID
            ),
            "CreateGroup" => groupService.CreateNetWorthWidgetGroupAsync(
                userId,
                new NetWorthWidgetGroupCreateRequest { WidgetSettingsId = widgetId }
            ),
            "ReorderGroups" => groupService.ReorderNetWorthWidgetGroupsAsync(
                userId,
                new NetWorthWidgetGroupReorderRequest
                {
                    WidgetSettingsId = widgetId,
                    OrderedGroupIds = [.. configuration.Groups.Select(g => g.ID).Reverse()],
                }
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
    }

    private static async Task AddLineToSecondGroupAsync(
        UserDataContext userDataContext,
        Guid widgetSettingsId
    )
    {
        var configuration = ReadConfiguration(userDataContext, widgetSettingsId);
        var group = configuration.Groups.ElementAt(1);
        group.Lines = [.. group.Lines, new NetWorthWidgetLine { Name = OtherLineName }];

        userDataContext.WidgetSettings.Single(ws => ws.ID == widgetSettingsId).Configuration =
            JsonSerializer.Serialize(configuration);
        await userDataContext.SaveChangesAsync();
    }

    private static NetWorthWidgetConfiguration ReadConfiguration(
        UserDataContext userDataContext,
        Guid widgetSettingsId
    ) =>
        JsonSerializer.Deserialize<NetWorthWidgetConfiguration>(
            userDataContext.WidgetSettings.Single(ws => ws.ID == widgetSettingsId).Configuration!
        )!;
}
