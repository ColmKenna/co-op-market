using System.Reflection;
using CoopMarket.Api.Modules;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.UnitTests;

public sealed class SqlErrorChecksTests
{
    [Theory]
    [InlineData(SqlErrorChecks.DuplicatePrimaryKey, true)]
    [InlineData(SqlErrorChecks.DuplicateIndexKey, false)]
    [InlineData(547, false)]
    [InlineData(1205, false)]
    public void Should_DetectDuplicatePrimaryKey_When_SqlExceptionHasErrorNumber(int errorNumber, bool expected)
    {
        DbUpdateException error = new("Save failed", CreateSqlException(errorNumber));

        Assert.Equal(expected, SqlErrorChecks.IsDuplicatePrimaryKey(error));
    }

    [Theory]
    [InlineData(SqlErrorChecks.DuplicatePrimaryKey, false)]
    [InlineData(SqlErrorChecks.DuplicateIndexKey, true)]
    [InlineData(547, false)]
    [InlineData(1205, false)]
    public void Should_DetectDuplicateIndexKey_When_SqlExceptionHasErrorNumber(int errorNumber, bool expected)
    {
        DbUpdateException error = new("Save failed", CreateSqlException(errorNumber));

        Assert.Equal(expected, SqlErrorChecks.IsDuplicateIndexKey(error));
    }

    [Theory]
    [InlineData(SqlErrorChecks.DuplicatePrimaryKey, true)]
    [InlineData(SqlErrorChecks.DuplicateIndexKey, true)]
    [InlineData(547, false)]
    [InlineData(1205, false)]
    public void Should_DetectDuplicateKey_When_SqlExceptionHasErrorNumber(int errorNumber, bool expected)
    {
        DbUpdateException error = new("Save failed", CreateSqlException(errorNumber));

        Assert.Equal(expected, SqlErrorChecks.IsDuplicateKey(error));
    }

    [Fact]
    public void Should_ReturnFalse_When_InnerExceptionIsNotSqlException()
    {
        DbUpdateException error = new("Save failed", new InvalidOperationException("Non-SQL error"));

        Assert.False(SqlErrorChecks.IsDuplicatePrimaryKey(error));
        Assert.False(SqlErrorChecks.IsDuplicateIndexKey(error));
        Assert.False(SqlErrorChecks.IsDuplicateKey(error));
    }

    [Fact]
    public void Should_ReturnFalse_When_InnerExceptionIsNull()
    {
        DbUpdateException error = new("Save failed");

        Assert.False(SqlErrorChecks.IsDuplicatePrimaryKey(error));
        Assert.False(SqlErrorChecks.IsDuplicateIndexKey(error));
        Assert.False(SqlErrorChecks.IsDuplicateKey(error));
    }

    private static SqlException CreateSqlException(int errorNumber)
    {
        ConstructorInfo sqlErrorCtor = typeof(SqlError)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .OrderBy(ctor => ctor.GetParameters().Length)
            .First(ctor => ctor.GetParameters() is [{ ParameterType: var first }, ..] && first == typeof(int));

        ParameterInfo[] parameters = sqlErrorCtor.GetParameters();
        object?[] args = new object?[parameters.Length];
        args[0] = errorNumber;
        for (int index = 1; index < parameters.Length; index++)
        {
            Type parameterType = parameters[index].ParameterType;
            args[index] = parameterType == typeof(string)
                ? string.Empty
                : parameterType.IsValueType
                    ? Activator.CreateInstance(parameterType)
                    : null;
        }

        SqlError sqlError = (SqlError)sqlErrorCtor.Invoke(args);

        SqlErrorCollection errorCollection = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true)!;
        MethodInfo addMethod = typeof(SqlErrorCollection).GetMethod("Add", BindingFlags.Instance | BindingFlags.NonPublic)!;
        addMethod.Invoke(errorCollection, [sqlError]);

        MethodInfo createException = typeof(SqlException).GetMethod(
            "CreateException",
            BindingFlags.Static | BindingFlags.NonPublic,
            [typeof(SqlErrorCollection), typeof(string)])!;
        return (SqlException)createException.Invoke(null, [errorCollection, "16.0.0"])!;
    }
}
