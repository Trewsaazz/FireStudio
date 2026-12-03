using FireStudio.App.Features.History;

namespace FireStudio.App.Tests.Features.History;

public sealed class SqlRedactionTests
{
    [Theory]
    [InlineData("create user ann password 'secret'", "create user ann password '***'")]
    [InlineData("ALTER USER bob SET PASSWORD 'it''s' FIRSTNAME 'Bob'", "ALTER USER bob SET PASSWORD '***' FIRSTNAME 'Bob'")]
    [InlineData("create or alter user c password 'a' using plugin Srp", "create or alter user c password '***' using plugin Srp")]
    [InlineData("alter user d password /* new */ 'b'", "alter user d password /* new */ '***'")]
    public void Passwords_AreHidden(string sql, string expected)
    {
        Assert.Equal(expected, SqlRedaction.Redact(sql));
    }

    [Theory]
    [InlineData("select 'password' from t where p = 'secret'")]
    [InlineData("-- password 'x'\nselect 1 from rdb$database")]
    [InlineData("select password from users")]
    public void OtherText_IsLeftAlone(string sql)
    {
        Assert.Equal(sql, SqlRedaction.Redact(sql));
    }
}
