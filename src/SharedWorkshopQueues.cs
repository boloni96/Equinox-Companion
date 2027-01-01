namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private static string EncodeSharedQueue(WorkshopQueueSave queue) => SharedWorkshopTemplate.Encode(queue);

    private SharedView DecodeSharedQueue(string payload)
    {
        if (retrievalCatalog == null)
        {
            LoadRetrievalCatalog();
            throw new InvalidOperationException("Loading the workshop catalogue. Open this queue again in a moment.");
        }
        var template = SharedWorkshopTemplate.Decode(payload, retrievalCatalog.Projects);
        int total = template.Items.Sum(e => e.Quantity);
        string[] lines = template.Items.Select(e =>
        {
            string group = e.WorkshopGroup.Length == 0 ? "" : e.WorkshopGroup + " · ";
            string purpose = e.Purpose switch
            {
                WorkshopPurpose.Registration => " · New sub",
                WorkshopPurpose.FrameOriginal => " · Frame",
                WorkshopPurpose.WeeklySpare => " · Spare",
                WorkshopPurpose.Upgrade => " · Upgrade",
                _ => ""
            };
            return $"{group}{e.Quantity} × {e.Name}{purpose}";
        }).ToArray();
        ulong character = Player.IsLoaded ? Player.ContentId : 0;
        return new SharedView($"{template.Name} · {template.Completed}/{total} collected by sender. " +
            $"Your copy starts at 0/{total} in an inactive queue without deliveries or refits.", lines, () =>
        {
            if (!Player.IsLoaded || character == 0 || Player.ContentId != character)
                throw new InvalidOperationException("Log in as the crafter and reopen this queue before copying.");
            template.SaveCopy(config, character);
            SaveConfiguration();
        });
    }
}
