using BudgetBoard.Database.Models;
using BudgetBoard.Service.Interfaces;
using BudgetBoard.WebAPI.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace BudgetBoard.WebAPI.Controllers;

[Route("api/[controller]")]
[ApiController]
public class SyncLogController(
    ILogger<SyncLogController> logger,
    UserManager<ApplicationUser> userManager,
    ISyncLogService syncLogService,
    IStringLocalizer<ApiLogStrings> logLocalizer,
    IStringLocalizer<ApiResponseStrings> responseLocalizer
) : ApiControllerBase<SyncLogController>(logger, logLocalizer, responseLocalizer)
{
    [HttpGet]
    [Authorize]
    public async Task<IActionResult> Read()
    {
        return await HandleRequestAsync(async () =>
        {
            var userId = userManager.GetUserId(User);

            if (string.IsNullOrWhiteSpace(userId) || !Guid.TryParse(userId, out var parsedUserId))
            {
                return Unauthorized();
            }

            return Ok(await syncLogService.ReadSyncLogsAsync(parsedUserId));
        });
    }

    [HttpGet("{syncLogId}")]
    [Authorize]
    public async Task<IActionResult> Read(string syncLogId)
    {
        return await HandleRequestAsync(async () =>
        {
            var userId = userManager.GetUserId(User);

            if (string.IsNullOrWhiteSpace(userId) || !Guid.TryParse(userId, out var parsedUserId))
            {
                return Unauthorized();
            }

            return Ok(await syncLogService.ReadSyncLogAsync(parsedUserId, syncLogId));
        });
    }

    [HttpDelete]
    [Authorize]
    public async Task<IActionResult> DeleteAll()
    {
        return await HandleRequestAsync(async () =>
        {
            var userId = userManager.GetUserId(User);

            if (string.IsNullOrWhiteSpace(userId) || !Guid.TryParse(userId, out var parsedUserId))
            {
                return Unauthorized();
            }

            await syncLogService.DeleteSyncLogsAsync(parsedUserId);
            return Ok();
        });
    }

    [HttpDelete("{syncLogId}")]
    [Authorize]
    public async Task<IActionResult> Delete(string syncLogId)
    {
        return await HandleRequestAsync(async () =>
        {
            var userId = userManager.GetUserId(User);

            if (string.IsNullOrWhiteSpace(userId) || !Guid.TryParse(userId, out var parsedUserId))
            {
                return Unauthorized();
            }

            await syncLogService.DeleteSyncLogAsync(parsedUserId, syncLogId);
            return Ok();
        });
    }
}
