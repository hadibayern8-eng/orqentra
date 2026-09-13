using FluentAssertions;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// The guard is a test asset, so it needs its own tests: a scanner nobody scanned is exactly the kind
/// of thing that passes for years while proving nothing. Every case below is one of the two failure
/// modes the previous designs had — a false positive that would force the check to be deleted, or a
/// false negative that would let a mutation through.
/// </summary>
public sealed class MigrationStatementGuardTests
{
    // ── False positives the naive scanners produced ───────────────────────────

    [Fact]
    public void AForeignKeyDeleteAction_IsNotMistakenForADeleteStatement()
    {
        const string sql = """
            CREATE TABLE child (
                id UUID PRIMARY KEY,
                parent_id UUID NOT NULL REFERENCES parent (id)
                    ON DELETE NO ACTION ON UPDATE NO ACTION
            );
            """;

        MigrationStatementGuard.Inspect(sql).Should().BeEmpty(
            "ON DELETE / ON UPDATE are clauses inside one CREATE TABLE, not statements");
    }

    [Fact]
    public void AnUpdatedAtColumn_DoesNotFalsePositive()
    {
        const string sql = "CREATE TABLE t (updated_at TIMESTAMPTZ NOT NULL DEFAULT now());";

        MigrationStatementGuard.Inspect(sql).Should().BeEmpty(
            "updated_at is an identifier; the substring scanner this guard replaces rejected it");
    }

    [Fact]
    public void ProseAndCommentsMentioningDml_AreIgnored()
    {
        const string sql = """
            -- This migration performs no INSERT, UPDATE, DELETE, MERGE or TRUNCATE of any kind.
            /* Not even a GRANT: privileges live in the operator script. */
            CREATE TABLE t (id UUID PRIMARY KEY);
            """;

        MigrationStatementGuard.Inspect(sql).Should().BeEmpty(
            "the file's own commentary explains what it does not do, and prose is not a statement");
    }

    [Fact]
    public void AStringLiteralContainingSqlKeywords_IsIgnored()
    {
        const string sql =
            "COMMENT ON TABLE t IS 'The epoch is incremented inside a compare-and-set UPDATE; " +
            "nothing here performs a DELETE.';";

        MigrationStatementGuard.Inspect(sql).Should().BeEmpty();
    }

    [Fact]
    public void EveryAllowedForm_IsAccepted()
    {
        const string sql = """
            SET LOCAL lock_timeout = '5s';
            CREATE TABLE t (id UUID PRIMARY KEY);
            CREATE INDEX t_idx ON t (id);
            CREATE UNIQUE INDEX t_key ON t (org, id);
            ALTER TABLE t ENABLE ROW LEVEL SECURITY;
            CREATE POLICY tenant_isolation ON t AS PERMISSIVE FOR ALL USING (true);
            COMMENT ON TABLE t IS 'a table';
            """;

        MigrationStatementGuard.Inspect(sql).Should().BeEmpty();
    }

    [Fact]
    public void TheAllowlist_IsExactlyTheFormsV038Uses()
    {
        // Pinned so that widening it is a visible diff to this test, not a quiet edit to a list.
        MigrationStatementGuard.AllowedStatementPrefixes.Should().Equal(
            "SET LOCAL",
            "CREATE TABLE",
            "CREATE INDEX",
            "CREATE UNIQUE INDEX",
            "ALTER TABLE",
            "CREATE POLICY",
            "COMMENT ON");
    }

    // ── Fail-loudly migration discipline ──────────────────────────────────────

    [Theory]
    [InlineData("CREATE TABLE IF NOT EXISTS t (id UUID PRIMARY KEY);")]
    [InlineData("CREATE INDEX IF NOT EXISTS t_idx ON t (id);")]
    [InlineData("CREATE UNIQUE INDEX IF NOT EXISTS t_key ON t (org, id);")]
    [InlineData("CREATE UNIQUE INDEX\n    IF NOT EXISTS t_key ON t (org, id);")]
    [InlineData("ALTER TABLE t ADD COLUMN IF NOT EXISTS c TEXT;")]
    public void IfNotExists_IsRejected_InsideAnOtherwiseAllowedForm(string sql)
    {
        MigrationStatementGuard.Inspect(sql).Should().ContainSingle(
                "a versioned migration must fail loudly on a pre-existing object; IF NOT EXISTS would " +
                "accept a same-named object whatever its definition")
            .Which.Reason.Should().Contain("IF NOT EXISTS");
    }

    [Theory]
    [InlineData("DROP POLICY IF EXISTS tenant_isolation ON t;")]
    [InlineData("DROP POLICY tenant_isolation ON t;")]
    [InlineData("DROP TABLE t;")]
    [InlineData("DROP TABLE IF EXISTS t;")]
    [InlineData("DROP INDEX i;")]
    [InlineData("DROP INDEX IF EXISTS i;")]
    public void EveryDropStatement_IsRejected_GuardedOrNot(string sql)
    {
        MigrationStatementGuard.Inspect(sql).Should().ContainSingle(
                "no DROP form is on the allowlist; the migration creates only new objects")
            .Which.Reason.Should().Contain("allowlist");
    }

    [Theory]
    [InlineData("ALTER TABLE t DROP CONSTRAINT c;")]
    [InlineData("ALTER TABLE t DROP COLUMN c;")]
    [InlineData("ALTER TABLE t ALTER COLUMN c DROP DEFAULT;")]
    [InlineData("ALTER TABLE t ALTER COLUMN c DROP NOT NULL;")]
    public void ADropHiddenInsideAnAllowedAlterTable_IsRejected(string sql)
    {
        MigrationStatementGuard.Inspect(sql).Should().ContainSingle(
                "ALTER TABLE is allowed for enabling and forcing RLS, never as a route to a destructive change")
            .Which.Reason.Should().Contain("DROP");
    }

    [Fact]
    public void AGuardedDropInsideAnAllowedAlterTable_ReportsBothTheDropAndTheGuard()
    {
        MigrationStatementGuard.Inspect("ALTER TABLE t DROP CONSTRAINT IF EXISTS c;")
            .Select(v => v.Reason)
            .Should().HaveCount(2)
            .And.Contain(r => r.Contains("DROP"))
            .And.Contain(r => r.Contains("IF EXISTS"));
    }

    [Fact]
    public void AnIdentifierMerelyContainingDrop_IsNotMistakenForADrop()
    {
        const string sql = "CREATE TABLE t (dropped_at TIMESTAMPTZ NULL, backdrop TEXT NULL);";

        MigrationStatementGuard.Inspect(sql).Should().BeEmpty(
            "the check is a whole-word DROP, not a substring");
    }

    [Fact]
    public void AStatementPrefixSpanningANewline_StillMatches()
    {
        const string sql = """
            ALTER TABLE
                connectors
                ADD CONSTRAINT c UNIQUE (organization_id, id);
            """;

        MigrationStatementGuard.Inspect(sql).Should().BeEmpty(
            "whitespace is normalised before the prefix comparison");
    }

    // ── False negatives an allowlist is supposed to catch ─────────────────────

    [Theory]
    [InlineData("DELETE FROM t WHERE id = '1';")]
    [InlineData("INSERT INTO t (id) VALUES ('1');")]
    [InlineData("UPDATE t SET id = '2';")]
    [InlineData("TRUNCATE TABLE t;")]
    [InlineData("MERGE INTO t USING s ON t.id = s.id WHEN MATCHED THEN DO NOTHING;")]
    [InlineData("GRANT SELECT ON t TO orqentra_api;")]
    [InlineData("REVOKE SELECT ON t FROM orqentra_api;")]
    [InlineData("CALL some_procedure();")]
    [InlineData("CREATE TRIGGER trg BEFORE UPDATE ON t FOR EACH ROW EXECUTE FUNCTION f();")]
    [InlineData("CREATE FUNCTION f() RETURNS void LANGUAGE sql AS 'SELECT 1';")]
    [InlineData("CREATE OR REPLACE FUNCTION f() RETURNS void LANGUAGE sql AS 'SELECT 1';")]
    [InlineData("DO 'BEGIN PERFORM 1; END';")]
    [InlineData("SELECT 1;")]
    public void EveryForbiddenTopLevelForm_IsRejected(string sql)
    {
        MigrationStatementGuard.Inspect(sql).Should().ContainSingle()
            .Which.Reason.Should().Contain("allowlist");
    }

    [Fact]
    public void ADataModifyingCte_IsRejected_BecauseItStartsWithWith()
    {
        // The case that defeats statement-initial VERB matching: the mutation is not the first word.
        const string sql = """
            WITH doomed AS (SELECT id FROM t)
            UPDATE t SET id = '2' WHERE id IN (SELECT id FROM doomed);
            """;

        MigrationStatementGuard.Inspect(sql).Should().ContainSingle()
            .Which.Statement.Should().StartWith("WITH");
    }

    [Fact]
    public void ADollarQuotedBlock_IsRejectedOutright()
    {
        const string sql = """
            DO $$
            BEGIN
                DELETE FROM t;
            END
            $$;
            """;

        MigrationStatementGuard.Inspect(sql).Should().ContainSingle()
            .Which.Reason.Should().Contain("dollar-quote");
    }

    [Fact]
    public void ADollarQuoteHiddenInsideAnOtherwiseAllowedStatement_IsAlsoRejected()
    {
        // Proves the dollar-quote rule is not merely about DO blocks: the splitter cannot be trusted
        // anywhere a dollar-quoted body could contain a semicolon.
        const string sql = "CREATE TABLE t (id UUID); CREATE INDEX i ON t (id); SELECT $tag$ ; $tag$;";

        MigrationStatementGuard.Inspect(sql).Should().ContainSingle()
            .Which.Reason.Should().Contain("dollar-quote");
    }

    [Fact]
    public void OneForbiddenStatementAmongManyAllowedOnes_IsStillFound()
    {
        const string sql = """
            SET LOCAL lock_timeout = '5s';
            CREATE TABLE t (id UUID PRIMARY KEY);
            INSERT INTO t (id) VALUES ('00000000-0000-4000-8000-000000000001');
            CREATE INDEX t_idx ON t (id);
            """;

        MigrationStatementGuard.Inspect(sql).Should().ContainSingle()
            .Which.Statement.Should().StartWith("INSERT");
    }
}
