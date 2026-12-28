using Hydronom.Studio.Client.Experiments;
using Hydronom.Studio.Client.ViewModels;
using Xunit;

namespace Hydronom.Studio.Tests;

public sealed class LabReportTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"hydronom-lab-{Guid.NewGuid():N}.json");
    public void Dispose() => File.Delete(_file);

    // Shape of research/intelligence-lab/schemas/analysis.json on development/intelligence-lab. The numbers are synthetic.
    private const string Report = """
        {"schema":"hydronom.lab.v1","summary":{"runs":4,"valid":3,"passed":2,"assessed":3,"completed":0,"missions":3,"pairs":1},
         "statistics":[
          {"metric":"energy_wh","group":["Mavera_USV",null,"Shadow"],"status":"INCONCLUSIVE","n":10,"baseline":0.05,"candidate":0.04,"delta":-0.01,"ci":[-0.02,0.001],"holm":0.4,"reason":"Holm >= 0.05"},
          {"metric":"mean_xte_m","group":["Mavera_USV",null,"Shadow"],"status":"INSUFFICIENT_DATA","n":0,"baseline":null,"ci":null}],
         "inputs":{},"rows":[],"issues":["row 4"],"config":{"axis":"learning_arm","levels":["Fixed","Active"],"label":"synthetic"},"matrix":[],"observed":{},"laterField":1}
        """;

    private LabReport Load(string text) { File.WriteAllText(_file, text); return LabReport.Load(_file); }

    [Fact]
    public void Report_IsShownAsWritten_WithGapsLeftEmpty()
    {
        var r = Load(Report);
        Assert.Equal(("synthetic", "Fixed", "Active", 4, 3, 2, 0, 1), (r.Label, r.Reference, r.Candidate, r.Runs, r.Valid, r.Passed, r.Completed, r.Issues));
        var vm = new ExperimentsViewModel();
        vm.OpenReport(_file);
        Assert.Equal(("Mavera_USV · Shadow", "-0.01", "-0.02 … 0.001", "INCONCLUSIVE"), (vm.LabRows[0].Source.Group, vm.LabRows[0].Difference, vm.LabRows[0].Interval, vm.LabRows[0].Source.Status));
        Assert.Equal(("—", "—", "—"), (vm.LabRows[1].Baseline, vm.LabRows[1].Interval, vm.LabRows[1].AdjustedP));
        vm.Verdict = "INSUFFICIENT_DATA";
        Assert.Equal("mean_xte_m", Assert.Single(vm.LabRows).Source.Metric);
        Assert.Equal(1, vm.Page);
    }

    [Theory]
    [InlineData("hydronom.lab.v1", "hydronom.lab.v2", "hydronom.lab.v2")]
    [InlineData("INCONCLUSIVE", "BETTER", "BETTER")]
    [InlineData("\"summary\"", "\"other\"", "hydronom.lab.v1")]
    [InlineData("\"runs\":4", "\"runs\":\"4\"", "hydronom.lab.v1")]
    [InlineData("}", "", "hydronom.lab.v1")]
    public void OtherVersionsAndDamagedReports_AreRefusedByName(string from, string to, string named) =>
        Assert.Contains(named, Assert.Throws<InvalidDataException>(() => Load(Report.Replace(from, to))).Message);
}
