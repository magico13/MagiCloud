using MagiCloud.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MagiCloud.Controllers;

[Route("api/")]
[ApiController]
public class DefaultController(StorageDbContext storageDb) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetAsync()
    {
        var storageReady = false;
        try
        {
            storageReady = await storageDb.Database.CanConnectAsync();
        }
        catch { }

        var obj = new Dictionary<string, object>
        {
            ["MagiCloud"] = "operational",
            ["Storage"] = storageReady ? "operational" : "error"
        };
        return Ok(obj);
    }
}