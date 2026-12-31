using System;
using System.Threading;
using System.Threading.Tasks;
using WolvenKit.Common;
using WolvenKit.Common.Model;
using WolvenKit.Common.Services;
using WolvenKit.Core.Interfaces;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.Helpers;

public static class RedTypeTemplateServiceHelper
{
    private static readonly SemaphoreSlim s_updateLock = new(1, 1);

    /// <summary>
    /// This is a helper method to correctly handle the Raw option when using RedTypeTemplateSelectionOption
    /// </summary>
    /// <param name="templateService"></param>
    /// <param name="templateOption"></param>
    /// <param name="fallbackType">type to be used for the Raw option</param>
    /// <returns></returns>
    public static IRedType CreateTypeInstanceFromSelectionOption(this RedTypeTemplateService templateService,
        RedTypeTemplateSelectionOption templateOption, Type fallbackType)
        => templateOption.Source switch
        {
            RedTypeTemplateSelectionOptionSource.Raw => RedTypeManager.CreateAndInitRedType(fallbackType),
            RedTypeTemplateSelectionOptionSource.User => templateService.CreateTypeInstance(templateOption, TemplateSource.User),
            RedTypeTemplateSelectionOptionSource.System => templateService.CreateTypeInstance(templateOption, TemplateSource.System),
            _ => throw new ArgumentOutOfRangeException(nameof(templateOption), templateOption.Source.ToString())
        };

    /// <summary>
    /// Updates the system templates from the remote WolvenKit/WolvenKit-Resources repository.
    /// </summary>
    /// <param name="loggerService"></param>
    /// <returns>true if templates are up to date or have been updated, false if status could not be verified or failed to download updated templates</returns>
    /// <remarks>Does not trigger the template service to load them from disk</remarks>
    public static async Task<bool> UpdateSystemTemplatesFromRemote(ILoggerService? loggerService = null)
    {
        await s_updateLock.WaitAsync();
        try
        {
            var result = await SystemResourceUpdater.Templates.UpdateAsync(templates: true,
                (id, message) => loggerService?.Warning(id, message));
            return result != ResourceUpdateResult.Failed;
        }
        finally
        {
            s_updateLock.Release();
        }
    }
}
