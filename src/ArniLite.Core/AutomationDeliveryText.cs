namespace ArniLite.Core
{
    public static class AutomationDeliveryText
    {
        public const int MaxLength = 3000;

        public static string Summary(string name, string when, string reply)
        {
            var title = string.IsNullOrWhiteSpace(name) ? "Arni" : name.Trim();
            var head = string.IsNullOrWhiteSpace(when) ? title : title + "\n" + when.Trim();
            var body = (reply ?? string.Empty).Trim();
            var text = body.Length == 0 ? head : head + "\n\n" + body;
            return text.Length <= MaxLength ? text : text.Substring(0, MaxLength);
        }
    }
}
