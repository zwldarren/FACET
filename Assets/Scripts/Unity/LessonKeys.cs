using System;
using Facet.Core;
using UnityEngine;

namespace Facet.Game
{
    /// <summary>
    /// The keys a lesson line names, drawn as keys. A line writes a key as a token and the coach shows it as a
    /// keycap - a highlighted, bold chip - so "Press 1" can no longer be read as "step 1" or a number on the map:
    ///
    /// <list type="bullet">
    /// <item><c>{key}</c> - the bar key of the building the line is about (its step's building).</item>
    /// <item><c>{key:Belt}</c> - the bar key of a named building. The bar numbers its keys by position, so a turret
    /// is 2 on a bar of two and 0 on a full one; naming the building keeps the line right when the bar changes.</item>
    /// <item><c>{key:N}</c>, <c>{key:Q}</c>, <c>{key:]}</c> - any other key, drawn as it is written.</item>
    /// </list>
    ///
    /// A building that is not on the bar is said as "its key", in plain words: there is no key to draw.
    /// </summary>
    public static class LessonKeys
    {
        private const string Open = "{key";

        /// <summary>Replace every key token in <paramref name="text"/> with a keycap.</summary>
        /// <param name="lineBuilding">The building the line is about, for a bare <c>{key}</c>.</param>
        /// <param name="barKey">The bar's key for a building, or null when the bar does not carry it.</param>
        /// <param name="cap">The keycap's colour, drawn translucent behind the key's letter.</param>
        public static string Expand(string text, BuildKind lineBuilding, Func<BuildKind, string> barKey, Color cap)
            => Expand(text, lineBuilding, barKey, key => Cap(key, cap));

        /// <summary>The same tokens for a label that draws no markup (the toast, the task card): the key in
        /// square brackets.</summary>
        public static string Plain(string text, BuildKind lineBuilding, Func<BuildKind, string> barKey)
            => Expand(text, lineBuilding, barKey, key => "[" + key + "]");

        /// <summary>How many characters a line shows once its tokens are keys - what a length budget is measured
        /// against, since "{key:Belt}" is ten characters of source and three on screen.</summary>
        public static int ShownLength(string text)
            => string.IsNullOrEmpty(text) ? 0 : Plain(text, BuildKind.Belt, _ => "0").Length;

        private static string Expand(string text, BuildKind lineBuilding, Func<BuildKind, string> barKey,
            Func<string, string> format)
        {
            if (string.IsNullOrEmpty(text) || !text.Contains(Open)) return text;

            var result = new System.Text.StringBuilder(text.Length + 64);
            int at = 0;
            while (at < text.Length)
            {
                int start = text.IndexOf(Open, at, StringComparison.Ordinal);
                if (start < 0)
                {
                    result.Append(text, at, text.Length - at);
                    break;
                }

                // "{key}" or "{key:...}"; anything else that starts "{key" is ordinary text.
                int close = text.IndexOf('}', start + Open.Length);
                bool bare = close == start + Open.Length;
                bool named = close > start + Open.Length && text[start + Open.Length] == ':';
                if (close < 0 || (!bare && !named))
                {
                    result.Append(text, at, start + Open.Length - at);
                    at = start + Open.Length;
                    continue;
                }

                // The "}" key itself: "{key:}}" closes on the second brace.
                if (named && close == start + Open.Length + 1 && close + 1 < text.Length && text[close + 1] == '}')
                    close++;

                result.Append(text, at, start - at);
                string key = bare
                    ? barKey(lineBuilding)
                    : KeyFor(text.Substring(start + Open.Length + 1, close - start - Open.Length - 1), barKey);
                result.Append(key == null ? "its key" : format(key));
                at = close + 1;
            }

            return result.ToString();
        }

        /// <summary>A building's name is its bar key; anything else is the key itself.</summary>
        private static string KeyFor(string name, Func<BuildKind, string> barKey)
            => Enum.TryParse(name, true, out BuildKind building) && Enum.IsDefined(typeof(BuildKind), building)
                ? barKey(building)
                : name;

        /// <summary>One keycap: the key in bold on a translucent chip of <paramref name="colour"/>, padded with
        /// non-breaking spaces so the chip is wider than the letter and never wraps away from it.</summary>
        public static string Cap(string key, Color colour)
        {
            Color chip = new Color(colour.r, colour.g, colour.b, 0.38f);
            return "<mark=#" + ColorUtility.ToHtmlStringRGBA(chip) + "><b> " + Escape(key) + " </b></mark>";
        }

        /// <summary>A key's own text is never read as markup: "&lt;" would otherwise open a tag.</summary>
        private static string Escape(string key) => key.Replace("<", "<noparse><</noparse>");
    }
}
