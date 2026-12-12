// [ai-assisted]
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Ответ канала: успех или текст ошибки и список изменений документа.
    /// </summary>
    internal static class Replies
    {
        public static string Ok(string id, JsonValue result, JsonValue changes, JsonValue documentInfo = null)
        {
            var body = JsonValue.Object();
            body.Set("id", JsonValue.String(id ?? string.Empty));
            body.Set("ok", JsonValue.FromBoolean(true));
            body.Set("result", result);
            body.Set("changes", changes);
            if (documentInfo is not null)
            {
                // Идентичность документа: сервер по ней привязывает мутации к одному документу
                body.Set("document", documentInfo);
            }

            return body.ToJson();
        }

        public static string Fail(string id, string message)
        {
            var body = JsonValue.Object();
            body.Set("id", JsonValue.String(id ?? string.Empty));
            body.Set("ok", JsonValue.FromBoolean(false));
            body.Set("error", JsonValue.String(message));
            body.Set("changes", EmptyChanges());
            return body.ToJson();
        }

        public static JsonValue EmptyChanges()
        {
            var changes = JsonValue.Object();
            changes.Set("created", JsonValue.Array());
            changes.Set("modified", JsonValue.Array());
            changes.Set("deleted", JsonValue.Array());
            return changes;
        }
    }
}
