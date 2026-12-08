using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Scripts;

public class ScriptCommandsTests
{
    private static T Is<T>(string statement) where T : ScriptCommand
    {
        var command = ScriptCommands.Classify(statement);
        return Assert.IsType<T>(command);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   -- only a comment")]
    public void Nothing_IsSql(string statement) => Is<ScriptCommand.Sql>(statement);

    [Theory]
    [InlineData("select 1 from rdb$database")]
    [InlineData("insert into t values (1)")]
    [InlineData("create table t (id int)")]
    [InlineData("grant select on t to public")]
    [InlineData("rollback to savepoint s1")]
    [InlineData("savepoint s1")]
    [InlineData("set time zone 'UTC'")]
    [InlineData("set bind of decfloat to double precision")]
    [InlineData("set decfloat round ceiling")]
    [InlineData("set role admin")]
    [InlineData("set trusted role")]
    [InlineData("set session idle timeout 5 minute")]
    [InlineData("set statement timeout 10")]
    [InlineData("set generator g to 5")]
    [InlineData("set statistics index idx1")]
    [InlineData("set")]
    [InlineData("drop table t")]
    [InlineData("create or alter procedure p as begin end")]
    public void SqlForFirebird(string statement) => Is<ScriptCommand.Sql>(statement);

    [Theory]
    [InlineData("commit", false)]
    [InlineData("COMMIT WORK", false)]
    [InlineData("commit retain", true)]
    [InlineData("commit work retain", true)]
    public void Commit(string statement, bool retain) => Assert.Equal(retain, Is<ScriptCommand.Commit>(statement).Retain);

    [Theory]
    [InlineData("rollback", false)]
    [InlineData("rollback work", false)]
    [InlineData("rollback retain", true)]
    public void Rollback(string statement, bool retain) => Assert.Equal(retain, Is<ScriptCommand.Rollback>(statement).Retain);

    [Fact]
    public void SetTransaction_CarriesIsolationAndUnsupportedOptions()
    {
        var plain = Is<ScriptCommand.SetTransaction>("set transaction read committed");
        Assert.Equal(TransactionIsolation.ReadCommitted, plain.Isolation);
        Assert.Empty(plain.Unsupported);

        var readOnly = Is<ScriptCommand.SetTransaction>("set transaction read only");
        Assert.Equal(["READ ONLY"], readOnly.Unsupported);
    }

    [Theory]
    [InlineData("set term ^", "^")]
    [InlineData("SET TERM ^^", "^^")]
    [InlineData("set term ;", ";")]
    public void SetTerm(string statement, string terminator) =>
        Assert.Equal(terminator, Is<ScriptCommand.SetTerm>(statement).Terminator);

    [Theory]
    [InlineData("set term", "set term")]
    public void SetTerm_WithoutTerminator_IsMalformed(string statement, string command) =>
        Assert.Equal(command, Is<ScriptCommand.Malformed>(statement).Command);

    [Theory]
    [InlineData("set autoddl on", true)]
    [InlineData("SET AUTODDL OFF", false)]
    [InlineData("set autoddl", true)]
    [InlineData("set auto on", true)]
    [InlineData("set auto off", false)]
    [InlineData("set auto", true)]
    public void SetAutoDdl(string statement, bool on) => Assert.Equal(on, Is<ScriptCommand.SetAutoDdl>(statement).On);

    [Theory]
    [InlineData("set bail on", true)]
    [InlineData("set bail off", false)]
    [InlineData("set bail", true)]
    public void SetBail(string statement, bool on) => Assert.Equal(on, Is<ScriptCommand.SetBail>(statement).On);

    [Theory]
    [InlineData("set autoddl maybe")]
    [InlineData("set bail 3")]
    public void SetOnOff_WithSomethingElse_IsMalformed(string statement) => Is<ScriptCommand.Malformed>(statement);

    [Theory]
    [InlineData("set names win1252", "WIN1252")]
    [InlineData("SET NAMES UTF8", "UTF8")]
    [InlineData("set names 'ISO8859_1'", "ISO8859_1")]
    public void SetNames(string statement, string charset) => Assert.Equal(charset, Is<ScriptCommand.SetNames>(statement).Charset.ToUpperInvariant());

    [Fact]
    public void SetNames_WithoutCharset_IsMalformed() => Is<ScriptCommand.Malformed>("set names");

    [Theory]
    [InlineData("set sql dialect 3", 3)]
    [InlineData("SET SQL DIALECT 1", 1)]
    public void SetSqlDialect(string statement, int dialect) => Assert.Equal(dialect, Is<ScriptCommand.SetSqlDialect>(statement).Dialect);

    [Theory]
    [InlineData("set sql dialect")]
    [InlineData("set sql dialect x")]
    [InlineData("set sql")]
    public void SetSqlDialect_WithoutANumber_IsMalformed(string statement) => Is<ScriptCommand.Malformed>(statement);

    [Theory]
    [InlineData("set rowcount 10", 10)]
    [InlineData("set maxrows 0", 0)]
    [InlineData("SET MAXROWS 500", 500)]
    public void SetMaxRows(string statement, int rows) => Assert.Equal(rows, Is<ScriptCommand.SetMaxRows>(statement).Rows);

    [Theory]
    [InlineData("set rowcount")]
    [InlineData("set rowcount -1")]
    [InlineData("set maxrows many")]
    public void SetMaxRows_WithoutAValidNumber_IsMalformed(string statement) => Is<ScriptCommand.Malformed>(statement);

    [Theory]
    [InlineData("set stats on")]
    [InlineData("set list")]
    [InlineData("set count on")]
    [InlineData("set echo off")]
    [InlineData("set heading off")]
    [InlineData("set plan on")]
    [InlineData("set planonly")]
    [InlineData("set width a 20")]
    [InlineData("set blob all")]
    [InlineData("set blobdisplay 1")]
    [InlineData("set warnings on")]
    [InlineData("set wng off")]
    [InlineData("set exec x")]
    [InlineData("set per_table_stats on")]
    [InlineData("set keep_tran_params on")]
    [InlineData("set explain on")]
    [InlineData("set time on")]
    [InlineData("show tables")]
    [InlineData("SHOW VERSION")]
    public void DisplayCommands_AreSkipped(string statement) =>
        Assert.Equal(statement.Trim(), Is<ScriptCommand.Display>(statement).Command);

    [Fact]
    public void Input_QuotedAndBare()
    {
        Assert.Equal("a.sql", Is<ScriptCommand.Input>("input 'a.sql'").Path);
        Assert.Equal("C:\\scripts\\my file.sql", Is<ScriptCommand.Input>("INPUT C:\\scripts\\my file.sql").Path);
        Assert.Equal("it's.sql", Is<ScriptCommand.Input>("input 'it''s.sql'").Path);
        Assert.Equal("..\\sub\\b.sql", Is<ScriptCommand.Input>("input ..\\sub\\b.sql -- a comment").Path);
    }

    [Fact]
    public void Input_WithoutAFile_IsMalformed() => Is<ScriptCommand.Malformed>("input");

    [Fact]
    public void Output_WithAndWithoutAFile()
    {
        Assert.Equal("log.txt", Is<ScriptCommand.Output>("output 'log.txt'").Path);
        Assert.Null(Is<ScriptCommand.Output>("output").Path);
    }

    [Fact]
    public void CreateDatabase_ReadsEveryClause()
    {
        var create = Is<ScriptCommand.CreateDatabase>(
            "create database 'C:\\data\\new.fdb' user sysdba password 'masterkey' role \"My Role\" page_size = 8192 " +
            "set names utf8 default character set win1252");

        Assert.Equal(new DatabaseLocation("", 3050, "C:\\data\\new.fdb"), create.Location);
        Assert.Equal("SYSDBA", create.User);
        Assert.Equal("masterkey", create.Password);
        Assert.Equal("My Role", create.Role);
        Assert.Equal(8192, create.PageSize);
        Assert.Equal("utf8", create.Charset);
        Assert.Equal("win1252", create.DefaultCharset);
        Assert.Empty(create.Unsupported);
    }

    [Fact]
    public void CreateDatabase_QuotedUserKeepsItsCase_AndSchemaIsASynonym()
    {
        var create = Is<ScriptCommand.CreateDatabase>("create schema 'x.fdb' user 'Alice' page_size 4096");

        Assert.Equal("Alice", create.User);
        Assert.Equal(4096, create.PageSize);
        Assert.Null(create.Password);
    }

    [Fact]
    public void CreateDatabase_ListsClausesItCannotHonour()
    {
        var create = Is<ScriptCommand.CreateDatabase>(
            "create database 'x.fdb' length 5000 pages page_size 8192 collation unicode user sysdba file 'x.f01' length 1000");

        Assert.Equal(8192, create.PageSize);
        Assert.Equal("SYSDBA", create.User);
        Assert.Equal(["length 5000 pages", "collation unicode", "file 'x.f01' length 1000"], create.Unsupported);
    }

    [Theory]
    [InlineData("create database")]
    [InlineData("create database x.fdb")]
    [InlineData("create database 'x.fdb' user")]
    [InlineData("create database 'x.fdb' page_size big")]
    [InlineData("create database 'wnet://srv/db'")]
    public void CreateDatabase_WithoutWhatItNeeds_IsMalformed(string statement) => Is<ScriptCommand.Malformed>(statement);

    [Fact]
    public void Connect_ReadsItsClauses_AndIgnoresCache()
    {
        var connect = Is<ScriptCommand.Connect>("connect 'inet://srv:3051/data/a.fdb' user sysdba password 'x' role admin cache 100");

        Assert.Equal(new DatabaseLocation("srv", 3051, "data/a.fdb"), connect.Location);
        Assert.Equal("SYSDBA", connect.User);
        Assert.Equal("x", connect.Password);
        Assert.Equal("ADMIN", connect.Role);
    }

    [Fact]
    public void Connect_Alone_UsesTheLocationOnly()
    {
        var connect = Is<ScriptCommand.Connect>("connect 'a.fdb'");

        Assert.Equal("a.fdb", connect.Location.Database);
        Assert.Null(connect.User);
        Assert.Null(connect.Password);
        Assert.Null(connect.Role);
    }

    [Theory]
    [InlineData("connect")]
    [InlineData("connect a.fdb")]
    [InlineData("connect 'a.fdb' user")]
    [InlineData("connect 'a.fdb' colour red")]
    [InlineData("connect 'wnet://srv/db'")]
    public void Connect_WithoutWhatItNeeds_IsMalformed(string statement) => Is<ScriptCommand.Malformed>(statement);

    [Theory]
    [InlineData("drop database")]
    [InlineData("DROP SCHEMA")]
    public void DropDatabase(string statement) => Is<ScriptCommand.DropDatabase>(statement);

    [Fact]
    public void DropDatabase_WithArguments_IsMalformed() => Is<ScriptCommand.Malformed>("drop database 'x.fdb'");

    [Theory]
    [InlineData("exit")]
    [InlineData("EXIT")]
    public void Exit(string statement) => Is<ScriptCommand.Exit>(statement);

    [Fact]
    public void Quit() => Is<ScriptCommand.Quit>("quit");

    [Theory]
    [InlineData("shell dir")]
    [InlineData("edit")]
    [InlineData("help")]
    [InlineData("?")]
    public void ShellEditAndHelp_AreRefused(string statement) => Is<ScriptCommand.Refused>(statement);

    [Theory]
    [InlineData("select * from t where x = 1 with lock", true)]
    [InlineData("select * from t with  /* c */ lock", true)]
    [InlineData("select 'with lock' from t", false)]
    [InlineData("select * from t", false)]
    [InlineData("-- with lock\nselect 1 from t", false)]
    public void TakesRowLocks(string sql, bool expected) => Assert.Equal(expected, ScriptCommands.TakesRowLocks(sql));

    [Theory]
    [InlineData("insert into t values (1)", true)]
    [InlineData("create table t (id int)", true)]
    [InlineData("execute procedure p", true)]
    [InlineData("select * from t", false)]
    [InlineData("with x as (select 1 from rdb$database) select * from x", false)]
    [InlineData("savepoint s", false)]
    [InlineData("release savepoint s", false)]
    [InlineData("rollback to savepoint s", false)]
    [InlineData("commit", false)]
    [InlineData("set autoddl on", false)]
    [InlineData("show tables", false)]
    [InlineData("connect 'a.fdb'", false)]
    [InlineData("", false)]
    public void ChangesData(string statement, bool expected) => Assert.Equal(expected, ScriptCommands.ChangesData(statement));

    [Theory]
    [InlineData("commit", true)]
    [InlineData("rollback to savepoint s", true)]
    [InlineData("show tables", true)]
    [InlineData("set sql dialect 3", true)]
    [InlineData("set names win1252", true)]
    [InlineData("set time", true)]
    [InlineData("set time zone 'UTC'", false)]
    [InlineData("create database 'x.fdb'", true)]
    [InlineData("drop schema", true)]
    [InlineData("connect 'x.fdb'", true)]
    [InlineData("select 1 from rdb$database", false)]
    [InlineData("create table t (id int)", false)]
    [InlineData("", true)]
    public void SqlChecker_SkipsExactlyTheClientStatements(string sql, bool isClient) => Assert.Equal(isClient, SqlChecker.IsClientStatement(sql));
}
