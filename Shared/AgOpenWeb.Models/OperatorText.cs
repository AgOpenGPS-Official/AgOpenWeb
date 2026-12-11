// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;

namespace AgOpenWeb.Models;

/// <summary>
/// What the operator is told, in words the web client translates (Docs/TRANSLATIONS.md): one or more
/// sentences, each an English template with named values (<c>"The turn would be {needed} long."</c>).
/// Each template is a key of <c>en.json</c> (<c>Tools/i18n-extract.py</c> collects the literals given to
/// <see cref="Say(string, OperatorValue[])"/> and <see cref="ThenSay"/>); the page translates each sentence
/// and fills in the values, a length in the operator's units (<c>js/operator-text.js</c>).
/// <para><b>On the wire</b> it is the toast's string (<see cref="Wire"/>): the sentences joined by
/// <see cref="SentenceMark"/>, each template followed by its values, each after a <see cref="ValueMark"/>
/// as <c>name=text</c> (words) or <c>name:unit=number</c> (a quantity, metric). One sentence with no values
/// is the plain template, as every host message was before: the page translates it whole.</para>
/// <para>Immutable: safe on any thread.</para>
/// </summary>
public sealed class OperatorText
{
    public const char SentenceMark = '\u001E';
    public const char ValueMark = '\u001F';

    private readonly (string Template, OperatorValue[] Values)[] _sentences;

    private OperatorText((string, OperatorValue[])[] sentences) => _sentences = sentences;

    /// <summary>A message of one sentence. <paramref name="template"/> must be a string literal, for
    /// <c>en.json</c>; its <c>{name}</c> places are filled from <paramref name="values"/>.</summary>
    public static OperatorText Say(string template, params OperatorValue[] values) => new(new[] { (template, values) });

    /// <summary>This message with one more sentence after it (a literal, as <see cref="Say(string, OperatorValue[])"/>).</summary>
    public OperatorText ThenSay(string template, params OperatorValue[] values) => Then(Say(template, values));

    /// <summary>This message with the sentences of <paramref name="next"/> after it.</summary>
    public OperatorText Then(OperatorText next)
    {
        var all = new (string, OperatorValue[])[_sentences.Length + next._sentences.Length];
        _sentences.CopyTo(all, 0);
        next._sentences.CopyTo(all, _sentences.Length);
        return new OperatorText(all);
    }

    /// <summary>A length in metres, shown to the operator in the units they use, to the metre.</summary>
    public static OperatorValue Metres(string name, double metres) => new(name, metres.ToString("F0", CultureInfo.InvariantCulture), "m");

    /// <summary>A speed in km/h, shown to the operator in the units they use, to the whole number.</summary>
    public static OperatorValue Speed(string name, double kmh) => new(name, kmh.ToString("F0", CultureInfo.InvariantCulture), "kmh");

    /// <summary>Words that are not translated (a name, a message from elsewhere).</summary>
    public static OperatorValue Words(string name, string text) => new(name, text, null);

    /// <summary>The message as the toast carries it to the page.</summary>
    public string Wire
    {
        get
        {
            var sb = new StringBuilder();
            for (int i = 0; i < _sentences.Length; i++)
            {
                if (i > 0) sb.Append(SentenceMark);
                sb.Append(_sentences[i].Template);
                foreach (var v in _sentences[i].Values)
                {
                    sb.Append(ValueMark).Append(v.Name);
                    if (v.Unit != null) sb.Append(':').Append(v.Unit);
                    sb.Append('=').Append(v.Text);
                }
            }
            return sb.ToString();
        }
    }

    /// <summary>The message in English, the values filled in (metric): for the log, a dump, a test.</summary>
    public override string ToString() => English(Wire);

    /// <summary>A message as the toast carries it (<see cref="Wire"/>), in English; a plain message as it is.</summary>
    public static string English(string wire)
    {
        if (wire.IndexOf(SentenceMark) < 0 && wire.IndexOf(ValueMark) < 0) return wire;
        var sentences = wire.Split(SentenceMark);
        for (int i = 0; i < sentences.Length; i++)
        {
            var parts = sentences[i].Split(ValueMark);
            var text = parts[0];
            for (int j = 1; j < parts.Length; j++)
            {
                int eq = parts[j].IndexOf('=');
                if (eq < 0) continue;
                var key = parts[j][..eq];
                var value = parts[j][(eq + 1)..];
                int colon = key.IndexOf(':');
                if (colon >= 0) { string unit = key[(colon + 1)..]; value += " " + (unit == "kmh" ? "km/h" : unit); key = key[..colon]; }
                text = text.Replace("{" + key + "}", value, StringComparison.Ordinal);
            }
            sentences[i] = text;
        }
        return string.Join(" ", sentences);
    }
}

/// <summary>A value in an <see cref="OperatorText"/>: its name in the template, its text (invariant), and its
/// unit when it is a quantity the page converts (<c>m</c>, <c>kmh</c>: the page's <c>UNIT_DEFS</c>).</summary>
public readonly record struct OperatorValue(string Name, string Text, string? Unit);
