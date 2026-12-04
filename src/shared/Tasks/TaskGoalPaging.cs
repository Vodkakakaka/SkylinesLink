namespace SkylinesLink.Shared.Tasks
{
    internal static class TaskGoalPaging
    {
        internal static bool IsWindowValid(bool text, bool title, long offset, long limit) =>
            offset >= 0 && offset <= (text ? title ? 128 : 2048 : 16) && limit >= 1 && limit <= (text ? 512 : 4);

        // The caller already validated Unicode and window bounds. Stop as soon
        // as this page and the presence of a following page are known.
        internal static bool TrySliceText(string value, int offset, int limit, out string page, out int? nextOffset)
        {
            page = string.Empty;
            nextOffset = null;
            int start = 0;
            for (int i = 0; i < offset; i++)
            {
                if (start == value.Length) return false;
                start += char.IsHighSurrogate(value[start]) ? 2 : 1;
            }
            int end = start;
            for (int i = 0; i < limit && end < value.Length; i++)
                end += char.IsHighSurrogate(value[end]) ? 2 : 1;
            page = value.Substring(start, end - start);
            if (end < value.Length) nextOffset = offset + limit;
            return true;
        }
    }
}
