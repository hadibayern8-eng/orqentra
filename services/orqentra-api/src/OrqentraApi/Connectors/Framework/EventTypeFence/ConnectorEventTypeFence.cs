using System.Globalization;

namespace OrqentraApi.Connectors.Framework.EventTypeFence;

/// <summary>
/// RUNTIME EVENT-TYPE H1c-F3 — the event-type fence of ONE admitted connector run: the connector's V042
/// fence generation column, read in the SAME ownership-row statement as the declaration that run was
/// coverage-admitted against, and frozen for the whole run.
///
/// <para>
/// PROTOCOL STATE, NOT CALLER INPUT. The only production construction is
/// <see cref="FromPersisted(long?)"/> in the execution eligibility service, from the persisted row (a structural
/// guard pins that). No request body, header, query string or configuration value can produce one, and the value
/// is never re-read during a run: a declaration narrowing that advances the generation mid-run leaves this run on
/// its original fence, which ingest (H1c-F4) will refuse.
/// </para>
///
/// <para>
/// NO DEFAULT. This is a class with a private constructor, so there is no <c>default</c> fence and no "missing
/// means generation 1": an absent or non-positive persisted value is corruption V042 rules out, and
/// <see cref="FromPersisted(long?)"/> refuses it with <see cref="ConnectorEventTypeFenceStateException"/>.
/// </para>
///
/// <para>
/// NOT ROUTINE OBSERVABLE DATA. <see cref="ToString"/> deliberately omits the number, so interpolating a fence
/// into a log line cannot publish it; the value leaves the process only as the
/// <see cref="HeaderName"/> header of an ingest dispatch.
/// </para>
/// </summary>
public sealed class ConnectorEventTypeFence
{
    /// <summary>The API → ingest request header (DF-6). Exactly one value: the base-10 generation.</summary>
    public const string HeaderName = "X-Orqentra-Event-Type-Fence";

    private ConnectorEventTypeFence(long generation) => Generation = generation;

    /// <summary>The frozen V042 generation; always &gt;= 1.</summary>
    public long Generation { get; }

    /// <summary>The header value: invariant-culture base-10 digits, no sign, separator or padding.</summary>
    public string HeaderValue => Generation.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The fence for a persisted generation. A null, zero or negative value is not a fence: it is schema or data
    /// corruption (V042 guarantees <c>NOT NULL CHECK (&gt;= 1)</c>), and it fails the run closed as an
    /// infrastructure fault — never a coverage refusal, never a source failure, never "assume 1".
    /// </summary>
    public static ConnectorEventTypeFence FromPersisted(long? generation)
        => generation is { } value && value >= 1
            ? new ConnectorEventTypeFence(value)
            : throw new ConnectorEventTypeFenceStateException();

    /// <summary>Never the number: a fence interpolated into a message must not publish protocol state.</summary>
    public override string ToString() => nameof(ConnectorEventTypeFence);
}

/// <summary>
/// The persisted fence generation was absent or not positive. Deliberately NOT an
/// <see cref="InvalidOperationException"/> or <see cref="ArgumentException"/> — the global filter gives those a
/// 409 / 400 meaning — so it reaches the default infrastructure arm (500). The message names no value.
/// </summary>
public sealed class ConnectorEventTypeFenceStateException : Exception
{
    public ConnectorEventTypeFenceStateException()
        : base("The connector's persisted event-type fence generation is not a valid positive value. V042 " +
               "guarantees one, so this is schema or data corruption; the run was refused.")
    {
    }
}

/// <summary>The closed run-failure reason for an ingest fence refusal (H1c-F3; ingest emits it from H1c-F4).</summary>
public static class ConnectorEventTypeFenceMessages
{
    /// <summary>
    /// A run whose frozen fence ingest refused: the connector's event-type declaration changed after the run was
    /// admitted. Not a vendor fault, not a payload fault, not a validate failure. Names no generation.
    /// </summary>
    public const string Superseded =
        "event_type_fence_superseded: the connector's event-type declaration changed after this run was " +
        "admitted, so the run stopped. The next run continues under the current declaration.";
}
