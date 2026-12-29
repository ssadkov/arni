using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using ArniLite.Core;

namespace ArniLite.Windows
{
    public static class AxTree
    {
        private static readonly HashSet<string> Interactive = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "button", "link", "textbox", "searchbox", "combobox", "checkbox", "radio",
            "tab", "menuitem", "menuitemcheckbox", "menuitemradio", "switch", "slider",
            "spinbutton", "option", "listbox", "treeitem",
        };

        private static readonly HashSet<string> Text = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "statictext", "heading", "paragraph", "labeltext", "image", "img", "listitem",
            "cell", "columnheader", "rowheader", "caption", "status", "alert", "note",
            "rootwebarea", "webarea",
        };

        public static IList<AxElement> Parse(string resultJson)
        {
            var found = new List<AxElement>();
            if (string.IsNullOrWhiteSpace(resultJson))
            {
                return found;
            }

            JObject root;
            try
            {
                root = JObject.Parse(resultJson);
            }
            catch (Exception)
            {
                return found;
            }

            var nodes = root["nodes"] as JArray;
            if (nodes == null || nodes.Count == 0)
            {
                return found;
            }

            var byId = new Dictionary<string, JObject>(StringComparer.Ordinal);
            var children = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var childSet = new HashSet<string>(StringComparer.Ordinal);
            var order = new List<string>();
            for (var i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i] as JObject;
                if (node == null)
                {
                    continue;
                }

                var id = node["nodeId"]?.ToString() ?? string.Empty;
                if (id.Length == 0 || byId.ContainsKey(id))
                {
                    continue;
                }

                byId[id] = node;
                order.Add(id);
                var kids = new List<string>();
                var raw = node["childIds"] as JArray;
                if (raw != null)
                {
                    for (var child = 0; child < raw.Count; child++)
                    {
                        var childId = raw[child]?.ToString() ?? string.Empty;
                        if (childId.Length == 0)
                        {
                            continue;
                        }

                        kids.Add(childId);
                        childSet.Add(childId);
                    }
                }

                children[id] = kids;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < order.Count; i++)
            {
                if (!childSet.Contains(order[i]))
                {
                    Walk(order[i], byId, children, seen, found);
                }
            }

            for (var i = 0; i < order.Count; i++)
            {
                Walk(order[i], byId, children, seen, found);
            }

            return found;
        }

        private static void Walk(string id, Dictionary<string, JObject> byId, Dictionary<string, List<string>> children, HashSet<string> seen, List<AxElement> found)
        {
            if (!seen.Add(id) || !byId.TryGetValue(id, out var node))
            {
                return;
            }

            if (!(node["ignored"] != null && node["ignored"].Type == JTokenType.Boolean && (bool)node["ignored"]))
            {
                var role = ValueOf(node["role"]);
                var name = ValueOf(node["name"]);
                var value = ValueOf(node["value"]);
                if (Interactive.Contains(role) || Text.Contains(role) || name.Length > 0 || value.Length > 0)
                {
                    found.Add(new AxElement
                    {
                        Role = role.Length == 0 ? "generic" : role,
                        Name = name,
                        Value = value,
                        BackendNodeId = BackendId(node),
                        Interactive = Interactive.Contains(role),
                        Expanded = ExpandedOf(node),
                    });
                }
            }

            if (!children.TryGetValue(id, out var kids))
            {
                return;
            }

            for (var i = 0; i < kids.Count; i++)
            {
                Walk(kids[i], byId, children, seen, found);
            }
        }

        private static bool ExpandedOf(JObject node)
        {
            var properties = node["properties"] as JArray;
            if (properties == null)
            {
                return false;
            }

            for (var i = 0; i < properties.Count; i++)
            {
                var property = properties[i] as JObject;
                if (property == null || (string)property["name"] != "expanded")
                {
                    continue;
                }

                var value = property["value"] as JObject;
                var flag = value?["value"];
                return flag != null && flag.Type == JTokenType.Boolean && (bool)flag;
            }

            return false;
        }

        private static int BackendId(JObject node)
        {
            var token = node["backendDOMNodeId"];
            if (token == null || token.Type == JTokenType.Null)
            {
                return 0;
            }

            try
            {
                return token.Value<int>();
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static string ValueOf(JToken token)
        {
            if (token == null)
            {
                return string.Empty;
            }

            if (token.Type == JTokenType.Object)
            {
                return (string)token["value"] ?? string.Empty;
            }

            return token.Type == JTokenType.String ? (string)token : string.Empty;
        }
    }
}
