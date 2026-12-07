// [ai-assisted]
using Neuro.RevitMcp.Wire;
using NUnit.Framework;

namespace Neuro.RevitMcp.Tests;

public sealed class CsvTableTests
{
    [Test]
    public void Parse_ReadsSemicolonRows()
    {
        var table = CsvTable.Parse("elementId;parameter;value\n123;Comments;Hello");

        Assert.That(table.Headers, Is.EqualTo(new[] { "elementId", "parameter", "value" }));
        Assert.That(table.Rows.Count, Is.EqualTo(1));
        Assert.That(CsvTable.Value(table.Rows[0], "elementid"), Is.EqualTo("123"));
        Assert.That(CsvTable.Value(table.Rows[0], "parameter"), Is.EqualTo("Comments"));
        Assert.That(CsvTable.Value(table.Rows[0], "value"), Is.EqualTo("Hello"));
    }

    [Test]
    public void Parse_ReadsQuotedDelimiterAndQuote()
    {
        var table = CsvTable.Parse("number,name\n\"A-01,1\",\"Sheet \"\"main\"\"\"");

        Assert.That(table.Rows.Count, Is.EqualTo(1));
        Assert.That(CsvTable.Value(table.Rows[0], "number"), Is.EqualTo("A-01,1"));
        Assert.That(CsvTable.Value(table.Rows[0], "name"), Is.EqualTo("Sheet \"main\""));
    }

    [Test]
    public void Parse_RejectsInconsistentColumnCount()
    {
        Assert.Throws<FormatException>(() => CsvTable.Parse("a,b\n1,2,3"));
    }
}
