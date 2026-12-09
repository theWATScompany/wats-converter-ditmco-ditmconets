using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Virinco.WATS.Interface;
using WATS.Testing;
using Xunit;
using Xunit.Abstractions;

namespace Virinco.WATS.Converter.DITMCO.Tests
{
    [SupportedOSPlatform("windows7.0")]
    public class ConverterTests : TextConverterTestBase
    {
        public ConverterTests(ITestOutputHelper output) : base(output) { }

        protected override IReportConverter_v2 CreateConverter() => new DITMCONETSConverter();

        private const string RunHeader = "NETS(R) Version 1.7.8440\n12 MAI 26 07:22:54\nC:\\PROGRAMS\\EXAMPLE.RO\n" +
            "EXAMPLE-PART Example product\nREV.2.0\nSERIAL N0: EXAMPLE-SERIAL\nOperator: EXAMPLE-OP\nTest Procedure:\n";
        private const string RunFooter = "; ERR,0\nNET errors: 000000\nBulk errors: 000000\nTwo point errors: 000000\nTotal Test Count: 000003\n";

        private UUTReport[] ConvertText(string text, DITMCONETSConverter converter = null)
        {
            Api.ClearCaptured();
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
            Assert.Null((converter ?? new DITMCONETSConverter()).ImportReport(Api, stream));
            Assert.All(Api.ValidationResults, result => Assert.True(result.IsValid, string.Join("; ", result.Errors)));
            return Api.CapturedReports.ToArray();
        }

        [Fact, Trait("TestMode", "ConvertOnly")]
        public void AppendedRunsRetainFailuresAndResetContext()
        {
            string failed = RunHeader + "F\tSMU\t48V\t100M\t.1S\t.1T\n; C\tSMU\t.5A\t9R\t.05S\t.01T\n" +
                "; BTB Interconnect\n: FF 00001 J1-1 NET_A\n: 00002 LOW 7.2M OHM J1-2 NET_B\n" +
                ": CV 00003 J1-3 NET_C\n: 00004 HIGH >30M OHM J1-4 NET_C\n" +
                ": XS 00003 J1-3 NET_C\n: 00005 WIRED 123m OHM\n" +
                ": XT 00004 J1-4 NET_C\n: ISOLATED >30M OHM J1-4 NET_C\n" + RunFooter + "TEST PASSED!!!\n";
            string passed = RunHeader.Replace("12 MAI", "13 MAI") + ": GG 00006 J2-1 POWER\n: 00007 PASS 12.95 uf J2-2 GND\n" + RunFooter;
            var converter = new DITMCONETSConverter();
            var reports = ConvertText(failed + passed, converter);
            Assert.Equal(2, reports.Length);
            Assert.Equal(UUTStatusType.Failed, reports[0].Status);
            Assert.Equal(UUTStatusType.Passed, reports[1].Status);
            Assert.Equal(new DateTime(2026, 5, 13, 7, 22, 54), reports[1].StartDateTime);
            var steps = reports[0].AllSteps.OfType<NumericLimitStep>().ToArray();
            Assert.Equal(4, steps.Length);
            Assert.Equal(new[] { StepStatusType.Failed, StepStatusType.Failed, StepStatusType.Done, StepStatusType.Done }, steps.Select(step => step.Status));
            Assert.Contains("From: 00004 J1-4 NET_C", steps[3].ReportText);
            Assert.Contains("From: 00001 J1-1 NET_A", steps[0].ReportText);
            Assert.Contains("Parameters: F", steps[0].ReportText);
            Assert.Contains("Parameters: C", steps[1].ReportText);
            Assert.Equal(0.123, steps[2].Tests[0].NumericValue, 10);
            Assert.Equal(StepStatusType.Failed, steps[0].Parent.Status);
            var capacitance = Assert.Single(reports[1].AllSteps.OfType<NumericLimitStep>());
            Assert.Equal(12.95, capacitance.Tests[0].NumericValue);
            Assert.Equal("uf", capacitance.Tests[0].Units);
            Assert.DoesNotContain("Parameters:", capacitance.ReportText);
            Assert.Equal("EXAMPLE", reports[1].GetRootSequenceCall().SequenceName);
            Assert.Single(ConvertText(passed, converter));
        }

        [Fact, Trait("TestMode", "ConvertOnly")]
        public void ReferenceMeasurementsAreNamedAfterTheNetUnderTest()
        {
            string text = RunHeader + "H SMU 0.200V 1.000K 60.00K 00.010S 00.005T\n" +
                ": FF 00010 PASS >1.200G OHM J5-4 NET_A\n" +
                ": HH 00010 J5-4 NET_A\n: 00002 PASS 7.917K OHM J5-1 GND\n" +
                ": FF 00011 PASS >1.200G OHM J5-6 NET_B\n" +
                ": HH 00011 J5-6 NET_B\n: 00002 LOW <154.9 OHM J5-1 GND\n" +
                ": CC 00012 J5-7 NET_C\n: 00013 PASS 0.750 OHM J5-8 NET_C\n" +
                ": GG 00014 J5-9 NET_D\n: 00015 PASS 12.50 uf J5-10 NET_E\n" +
                ": TT 00017 J5-12 NET_F\n: 00018 PASS 1.000 OHM J5-13 NET_F\n" +
                ": HH 00016 J5-11 " + new string('N', 120) + "\n: 00002 PASS 9.000K OHM J5-1 GND\n" + RunFooter;
            var steps = Assert.Single(ConvertText(text)).AllSteps.OfType<NumericLimitStep>().ToArray();
            Assert.Equal(new[]
            {
                "FF 00010 J5-4",
                "HH 00010 J5-4 NET_A - J5-1 GND",
                "FF 00011 J5-6",
                "HH 00011 J5-6 NET_B - J5-1 GND",
                "CC 00013 J5-8",
                "GG 00014 J5-9 NET_D - J5-10 NET_E",
                "TT 00018 J5-13",
            }, steps.Take(7).Select(step => step.Name));
            Assert.Equal(StepStatusType.Failed, steps[3].Status);
            Assert.Contains("Source: : 00002 LOW <154.9 OHM J5-1 GND", steps[3].ReportText);
            Assert.Contains("From: 00011 J5-6 NET_B", steps[3].ReportText);
            Assert.Equal(100, steps[7].Name.Length);
            Assert.StartsWith("HH 00016 J5-11 NNN", steps[7].Name);
            Assert.EndsWith("...", steps[7].Name);
        }

        [Fact, Trait("TestMode", "ConvertOnly")]
        public void ReferenceMeasurementsCarryTheLimitsOfTheActiveParameterLine()
        {
            string text = RunHeader +
                "H\tSMU\t0.200V\t1.000K\t60.00K\t00.010S\t00.005T\t \n" +
                "A\tSMU\t1.000V\t126.0\t     \t00.010S\t00.005T\t \n" +
                "B\tSMU\t1.000V\t     \t390.0\t00.010S\t00.005T\t \n" +
                "F\tSMU\t1.000V\t1.000K \t     \t00.020S\t00.010T\t \n" +
                "; F\tSMU\t1.000V\t1.000K \t00.020S\t00.010T\t\n" +
                ": FF 00001 PASS 221.4 OHM J6-1 NET_A\n" +
                ": HH 00001 J6-1 NET_A\n: 00002 LOW <154.9 OHM J6-2 GND\n" +
                ": HH 00003 J6-3 NET_B\n: 00002 PASS 7.917K OHM J6-2 GND\n" +
                ": AA 00004 J6-4 NET_C\n: 00002 PASS 150.0 OHM J6-2 GND\n" +
                "; B\tSMU\t1.000V\t390.0\t00.010S\t00.005T\t\n" +
                ": BB 00005 J6-5 NET_D\n: 00002 PASS 0.250K OHM J6-2 GND\n" +
                "H\tSMU\t0.200V\t2.000K\t50.00K\t00.010S\t00.005T\t \n" +
                ": HH 00006 J6-6 NET_E\n: 00002 HIGH 75.00K OHM J6-2 GND\n" +
                ": HH 00007 J6-7 NET_F\n: 00008 WIRED 0.100 OHM J6-2 GND\n" + RunFooter;
            var steps = Assert.Single(ConvertText(text)).AllSteps.OfType<NumericLimitStep>().ToArray();
            Assert.Equal(7, steps.Length);

            var point = steps[0].Tests[0];
            Assert.Equal("FF 00001 J6-1", steps[0].Name);
            Assert.Equal(CompOperatorType.GT, point.CompOperator);
            Assert.Equal(1000, point.LowLimit, 6);

            var failed = steps[1].Tests[0];
            Assert.Equal("HH 00001 J6-1 NET_A - J6-2 GND", steps[1].Name);
            Assert.Equal(CompOperatorType.GELE, failed.CompOperator);
            Assert.Equal(1000, failed.LowLimit, 6);
            Assert.Equal(60000, failed.HighLimit, 6);
            Assert.Equal(154.9, failed.NumericValue, 6);
            Assert.Equal(StepStatusType.Failed, steps[1].Status);

            Assert.Equal(CompOperatorType.GELE, steps[2].Tests[0].CompOperator);
            Assert.Equal(StepStatusType.Passed, steps[2].Status);

            Assert.Equal(CompOperatorType.GE, steps[3].Tests[0].CompOperator);
            Assert.Equal(126.0, steps[3].Tests[0].LowLimit, 6);

            Assert.Equal(CompOperatorType.LE, steps[4].Tests[0].CompOperator);
            Assert.Equal(390.0, steps[4].Tests[0].LowLimit, 6);
            Assert.Contains("Parameters: B\tSMU\t1.000V\t390.0\t00.010S", steps[4].ReportText);

            var changed = steps[5].Tests[0];
            Assert.Equal(CompOperatorType.GELE, changed.CompOperator);
            Assert.Equal(2000, changed.LowLimit, 6);
            Assert.Equal(50000, changed.HighLimit, 6);
            Assert.Equal(StepStatusType.Failed, steps[5].Status);

            Assert.Equal(StepStatusType.Done, steps[6].Status);
            Assert.Equal(CompOperatorType.LOG, steps[6].Tests[0].CompOperator);
        }

        [Fact, Trait("TestMode", "ConvertOnly")]
        public void ThresholdModesFSTHaveAMinimumAndCAMaximum()
        {
            string text = RunHeader +
                "C\tSMU\t0.100A\t     \t09.00\t00.010S\t00.001T\t \n" +
                ": CV 00001 J8-2 NET_A\n: 00001 PASS 1.515 OHM J8-1 NET_A\n" +
                "; F SMU 0.200V 0.900K 00.200S 00.100T\n" +
                ": FF 00415 PASS 45.80K OHM J8-26 NET_B\n" +
                ": FF 00416 LOW 0.512K OHM J8-27 NET_C\n" +
                "; C SMU 0.025A 09.00 00.100S 00.010T\n" +
                ": CV 00005 J8-1 NET_A\n: 00005 HIGH 12.50 OHM J8-5 NET_A\n" +
                "; T SMU 1.000V 2.000K 00.200S 00.100T\n" +
                ": TT 00007 PASS 30.00K OHM J8-6 NET_D\n" +
                ": TT 00008 LOW 1.200K OHM J8-7 NET_E\n" +
                "; S SMU 1.000V 5.000K 00.200S 00.100T\n" +
                ": SS 00009 PASS 12.00K OHM J8-8 NET_F\n" + RunFooter;
            var steps = Assert.Single(ConvertText(text)).AllSteps.OfType<NumericLimitStep>().ToArray();
            Assert.Equal(7, steps.Length);

            Assert.Equal(CompOperatorType.LT, steps[0].Tests[0].CompOperator);
            Assert.Equal(9.0, steps[0].Tests[0].LowLimit, 6);
            Assert.Equal(StepStatusType.Passed, steps[0].Status);

            Assert.Equal("FF 00415 J8-26", steps[1].Name);
            Assert.Equal(CompOperatorType.GT, steps[1].Tests[0].CompOperator);
            Assert.Equal(900, steps[1].Tests[0].LowLimit, 6);
            Assert.Equal(StepStatusType.Passed, steps[1].Status);
            Assert.Equal(CompOperatorType.GT, steps[2].Tests[0].CompOperator);
            Assert.Equal(StepStatusType.Failed, steps[2].Status);

            Assert.Equal(CompOperatorType.LT, steps[3].Tests[0].CompOperator);
            Assert.Equal(9.0, steps[3].Tests[0].LowLimit, 6);
            Assert.Equal(StepStatusType.Failed, steps[3].Status);

            Assert.Equal("TT 00007 J8-6", steps[4].Name);
            Assert.Equal(CompOperatorType.GT, steps[4].Tests[0].CompOperator);
            Assert.Equal(2000, steps[4].Tests[0].LowLimit, 6);
            Assert.Equal(StepStatusType.Passed, steps[4].Status);
            Assert.Equal(CompOperatorType.GT, steps[5].Tests[0].CompOperator);
            Assert.Equal(StepStatusType.Failed, steps[5].Status);

            Assert.Equal(CompOperatorType.GT, steps[6].Tests[0].CompOperator);
            Assert.Equal(5000, steps[6].Tests[0].LowLimit, 6);
            Assert.Equal(StepStatusType.Passed, steps[6].Status);
        }

        [Fact, Trait("TestMode", "ConvertOnly")]
        public void AnAmbiguousEchoLineDoesNotInventALimit()
        {
            string text = RunHeader + "; B\tSMU\t1.000V\t390.0\t00.010S\t00.005T\t\n" +
                ": BB 00001 J7-1 NET_A\n: 00002 PASS 250.0 OHM J7-2 GND\n" +
                "B\tSMU\t1.000V\t126.0\t     \t00.010S\t00.005T\t \n" +
                "; B\tSMU\t1.000V\t390.0\t00.010S\t00.005T\t\n" +
                ": BB 00003 J7-3 NET_B\n: 00002 PASS 250.0 OHM J7-2 GND\n" + RunFooter;
            var steps = Assert.Single(ConvertText(text)).AllSteps.OfType<NumericLimitStep>().ToArray();
            Assert.All(steps, step => Assert.Equal(CompOperatorType.LOG, step.Tests[0].CompOperator));
            Assert.All(steps, step => Assert.Equal(StepStatusType.Passed, step.Status));
        }

        [Fact, Trait("TestMode", "ConvertOnly")]
        public void OptionalMetadataAndConfiguredFieldsDoNotUseStationIdentity()
        {
            const string metadata = "; BTB TEST_INFO\nTest Station Serial No: STATION-ONLY\n" +
                "Custom Unit: UNIT-EXAMPLE\nCustom Part: PART-EXAMPLE\nFixture: FIXTURE-EXAMPLE\n; ETB TEST_INFO\n";
            string text = RunHeader + metadata + ": FF 00001 PASS 1G OHM J1-1 NET_A\n" + RunFooter;
            Assert.Equal("EXAMPLE-SERIAL", Assert.Single(ConvertText(text)).SerialNumber);
            var configured = new DITMCONETSConverter(new Dictionary<string, string>
            {
                { "serialNumberField", "Custom Unit" }, { "partNumberField", "Custom Part" }, { "requiredFields", "Fixture" }
            });
            var report = Assert.Single(ConvertText(text, configured));
            Assert.Equal("UNIT-EXAMPLE", report.SerialNumber);
            Assert.Equal("PART-EXAMPLE", report.PartNumber);
            Assert.Throws<InvalidDataException>(() => ConvertText(text.Replace("Fixture: FIXTURE-EXAMPLE\n", ""), configured));
            Assert.Throws<InvalidDataException>(() => ConvertText(text.Replace("SERIAL N0: EXAMPLE-SERIAL\n", "")));
            Assert.Empty(Api.CapturedReports);
        }

        [Theory, Trait("TestMode", "ConvertOnly")]
        [InlineData("not a NETS log")]
        [InlineData(RunHeader + ": FF 00001 PASS bad OHM J1-1 NET_A\n" + RunFooter)]
        [InlineData(RunHeader + ": FF 00001 UNKNOWN 10 OHM J1-1 NET_A\n" + RunFooter)]
        [InlineData(RunHeader + ": FF 00001 PASS 10 OHM J1-1 NET_A\n; ERR,0\n")]
        public void InvalidRunsNeverSubmit(string text)
        {
            Assert.Throws<InvalidDataException>(() => ConvertText(text));
            Assert.Empty(Api.CapturedReports);
        }

        [Fact, Trait("TestMode", "ConvertOnly")]
        public void InvalidLaterRunPreventsPartialSubmission()
        {
            Assert.Throws<InvalidDataException>(() => ConvertText(RunHeader + RunFooter + RunHeader));
            Assert.Empty(Api.CapturedReports);
        }

        [ExternalArchiveFact, Trait("TestMode", "ExternalArchive")]
        public void ExternalArchive_AllRunsAndMeasurements()
        {
            string path = Environment.GetEnvironmentVariable("DITMCO_TEST_ARCHIVE");
            Assert.True(File.Exists(path), "Set DITMCO_TEST_ARCHIVE to a local ZIP; raw customer logs must remain outside Public/.");
            using var archive = ZipFile.OpenRead(path);
            var entries = archive.Entries.Where(entry => entry.Name.EndsWith(".LOG", StringComparison.OrdinalIgnoreCase)).ToArray();
            Assert.NotEmpty(entries);
            var errors = new List<string>();
            int runCount = 0, measurementCount = 0, failedCount = 0;
            for (int fileIndex = 0; fileIndex < entries.Length; fileIndex++)
            {
                try
                {
                    using var reader = new StreamReader(entries[fileIndex].Open());
                    string text = reader.ReadToEnd();
                    var runs = Regex.Split(text, @"(?m)(?=^NETS\(R\) Version)").Where(run => !string.IsNullOrWhiteSpace(run)).ToArray();
                    var reports = ConvertText(text);
                    Assert.Equal(runs.Length, reports.Length);
                    for (int runIndex = 0; runIndex < runs.Length; runIndex++)
                    {
                        string source = runs[runIndex];
                        var report = reports[runIndex];
                        var rows = source.Split('\n').Where(line => line.TrimStart().StartsWith(":"))
                            .Where(line => Regex.IsMatch(line, @"\b(PASS|FAIL|LOW|HIGH|WIRED|ISOLATED)\b")).ToArray();
                        var steps = report.AllSteps.OfType<NumericLimitStep>().ToArray();
                        Assert.Equal(rows.Length, steps.Length);
                        Assert.Equal(Regex.Match(source, @"(?m)^\s*SERIAL N0:\s*(\S+)").Groups[1].Value, report.SerialNumber);
                        var product = Regex.Match(source, @"(?m)^\s*(\S+) [^\r\n]+\r?\n\s*REV\.");
                        Assert.True(product.Success);
                        Assert.Equal(product.Groups[1].Value, report.PartNumber);
                        string timestamp = source.Split('\n')[1].Trim().Replace("MAI", "MAY").Replace("OKT", "OCT").Replace("DES", "DEC");
                        Assert.Equal(DateTime.ParseExact(timestamp, "dd MMM yy HH:mm:ss", CultureInfo.InvariantCulture), report.StartDateTime);
                        bool failed = Regex.IsMatch(source, @"(?m)^:.*\b(FAIL|LOW|HIGH)\b|TEST FAILED")
                            || Regex.Matches(source, @"(?m)^.*errors:\s*(\d+)").Any(match => int.Parse(match.Groups[1].Value) > 0);
                        Assert.Equal(failed ? UUTStatusType.Failed : UUTStatusType.Passed, report.Status);
                        for (int rowIndex = 0; rowIndex < rows.Length; rowIndex++)
                        {
                            string row = rows[rowIndex].Trim();
                            Assert.StartsWith("Source: " + row, steps[rowIndex].ReportText);
                            var expected = Regex.Match(row, @"\b(PASS|FAIL|LOW|HIGH|WIRED|ISOLATED)\s+([<>]=?)?([-+\d.]+)([GMKm]?)\s+(\S+)");
                            Assert.True(expected.Success);
                            decimal scale = expected.Groups[4].Value switch { "G" => 1000000000m, "M" => 1000000m, "K" => 1000m, "m" => .001m, _ => 1m };
                            double value = (double)(decimal.Parse(expected.Groups[3].Value, CultureInfo.InvariantCulture) * scale);
                            var measurement = Assert.Single(steps[rowIndex].Tests);
                            Assert.True(Math.Abs(measurement.NumericValue - value) <= Math.Max(1e-10, Math.Abs(value) * 1e-12));
                            Assert.Equal(expected.Groups[5].Value, measurement.Units);
                            var status = expected.Groups[1].Value == "PASS" ? StepStatusType.Passed : expected.Groups[1].Value == "WIRED" || expected.Groups[1].Value == "ISOLATED" ? StepStatusType.Done : StepStatusType.Failed;
                            Assert.Equal(status, steps[rowIndex].Status);
                            if (status == StepStatusType.Failed)
                                Assert.Equal(StepStatusType.Failed, steps[rowIndex].Parent.Status);
                        }
                        runCount++;
                        measurementCount += rows.Length;
                        if (failed)
                            failedCount++;
                    }
                }
                catch (Exception exception) { errors.Add($"File #{fileIndex + 1}: {exception.Message}"); }
            }
            Output.WriteLine($"Files={entries.Length}; runs={runCount}; measurements={measurementCount}; failed runs={failedCount}; errors={errors.Count}");
            Assert.True(errors.Count == 0, string.Join("\n", errors));
        }

        [Fact, Trait("TestMode", "ConvertOnly")]
        public void LegacyHeaderWithoutMetadataRetainsIdentityAndMeasurements()
        {
            const string text = "NETS(R) Version 1.0.6899\n06 OKT 21 11:41:48\nC:\\PROGRAMS\\EXAMPLE.RO\n" +
                "  EXAMPLE-PART Example product\n  REV.1.0.0\n  SERIAL N0: EXAMPLE-SERIAL\n" +
                "  Test Prosedure: EXAMPLE-TEST\n; ENB,CES,PAT\n" +
                ":       FF  00115        PASS  >1.065G    OHM J1-1 NET_A\n" +
                "; ERR,0\nNET errors: 000000\nBulk errors: 000000\nTwo point errors: 000000\nTotal Test Count: 000001\n";
            var api = new SimulatedTDM();
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
            Assert.Null(new DITMCONETSConverter().ImportReport(api, stream));
            var report = Assert.Single(api.CapturedReports);
            Assert.Equal("EXAMPLE-SERIAL", report.SerialNumber);
            Assert.Equal("EXAMPLE-PART", report.PartNumber);
            Assert.Equal(new System.DateTime(2021, 10, 6, 11, 41, 48), report.StartDateTime);
            var measurement = Assert.Single(report.AllSteps.OfType<NumericLimitStep>());
            Assert.Equal(1.065e9, Assert.Single(measurement.Tests).NumericValue);
            Assert.Contains(">1.065G", measurement.ReportText);
        }

        private const string Trailer = "; ERR,0\nNET errors:               000000\nBulk errors:              000000\n" +
            "Two point errors:         000000\nTotal Test Count:         000002\n  ****                  TEST PASSED!!!                 ****\n";

        [Fact, Trait("TestMode", "ConvertOnly")]
        public void HeaderFieldsWithoutTestInfoBlockProvideIdentity()
        {
            const string text = "NETS(R) Version 1.7.8440\n03 FEB 26 08:15:00\nC:\\PROGRAMS\\EXAMPLE.RO\n; SEL R:\\LOGS\\EXAMPLE.LOG\n" +
                "  --------------------------------------------------------------------\n" +
                "                              EXAMPLE\n  \n               EX1234 Example board\n" +
                "  Test SW Revision:REV.1.0.2\n  SERIAL:EXAMPLE-SERIAL\n  Test Operator ID:1234\n" +
                "  --------------------------------------------------------------------\n          Test Prosedure:\n" +
                "; inp,\"RUN=Y, STOP=A\",Y YA\nRUN=Y, STOP=A\\Y\n; IF 'YA' = \"A\" SKP 99\n" +
                "F\tSMU\t50V\t10.00M \t     \t00.100S\t00.100T\t \n; BTB Interconnect_Tests\n" +
                ":       FF  00001        PASS  >1.500G    OHM J1-1 NET_A\n" +
                ":       CC  00002                             J1-2 NET_B\n" +
                ":                  00003 PASS   1.250     OHM J1-3 NET_B\n; ETB Interconnect_Tests\n" + Trailer;
            var report = Assert.Single(ConvertText(text));
            Assert.Equal("EXAMPLE-SERIAL", report.SerialNumber);
            Assert.Equal("EX1234", report.PartNumber);
            Assert.Equal("1234", report.Operator);
            Assert.Equal("REV.1.0.2", report.SequenceVersion);
            Assert.Equal("EXAMPLE", report.GetRootSequenceCall().SequenceName);
            Assert.Equal(UUTStatusType.Passed, report.Status);
            Assert.Equal(2, report.AllSteps.OfType<NumericLimitStep>().Count());
            Assert.Equal("PART-OVERRIDE", Assert.Single(ConvertText(text,
                new DITMCONETSConverter(new Dictionary<string, string> { { "partNumber", "PART-OVERRIDE" } }))).PartNumber);
        }

        [Fact, Trait("TestMode", "ConvertOnly")]
        public void LongProgramPathAndSimulationRunStillConvert()
        {
            string program = "C:\\PROGRAMS\\" + string.Join("\\", Enumerable.Repeat("EXAMPLE FOLDER", 7)) + "\\EXAMPLE_PROGRAM.RO";
            Assert.True(program.Length > 100);
            string text = "NETS(R) Version 1.7.8440\nSimulation MODE, THIS IS A SIMULATION!\n04 FEB 26 14:05:10\n" + program + "\n" +
                "; SEL R:\\LOGS\\EXAMPLE.LOG\n; BTB TEST_INFO\n  SERIAL:EXAMPLE-SERIAL\n  Revision of UUT:1\n" +
                "  Test SW Revision:1.0.0\n  Test Operator ID:1234\n  UUT Part No:EXAMPLE-PART\n  UUT Manufacturing Date Year:\n; ETB TEST_INFO\n" +
                "               EX1234 Example board\n               SERIAL N0:     EXAMPLE-SERIAL\n               Operator:      1234\n" +
                "; CMP,1V\nB\tSMU\t1.000V\t100.0\t200.0\t00.010S\t00.005T\t \n" +
                ":       BB  00010                             J2-1 GND\n:                  00011 PASS   150.5     OHM J2-2 NET_A\n" +
                ":       AA  00010                             J2-1 GND\n:                  00012 PASS   0.125K    OHM J2-3 NET_B\n" +
                "SAL,R:\\LOGS\\EXAMPLE_PASSED.log\n" + Trailer.Replace("NET errors", " \n****SIMULATION TEST RESULTS****\n \nNET errors");
            var report = Assert.Single(ConvertText(text));
            Assert.Equal("EXAMPLE-SERIAL", report.SerialNumber);
            Assert.Equal("EXAMPLE-PART", report.PartNumber);
            Assert.Equal("1", report.PartRevisionNumber);
            var stored = Assert.Single(report.MiscInfo, info => info.Description == "NETS Program").DataString;
            Assert.Equal(100, stored.Length);
            Assert.EndsWith("\\EXAMPLE_PROGRAM.RO", stored);
            Assert.Contains(report.MiscInfo, info => info.Description == "NETS Simulation");
            Assert.Equal(new[] { 150.5, 125.0 }, report.AllSteps.OfType<NumericLimitStep>().Select(step => step.Tests[0].NumericValue));
        }

        [Fact, Trait("TestMode", "ConvertOnly")]
        public void ConvertOnly_AllFiles() => RunAllFiles(TestMode.ConvertOnly);

        [Theory, Trait("TestMode", "ConvertOnly")]
        [InlineData("legacy-pass.LOG", "SYNTHETIC-001", "SYNTHETIC-PART-A", "Passed", 3)]
        [InlineData("metadata-fail.LOG", "SYNTHETIC-002", "SYNTHETIC-PART-B", "Failed", 5)]
        [InlineData("appended-retest.LOG", "SYNTHETIC-003", "SYNTHETIC-PART-C", "Failed,Passed", 4)]
        public void PublicExamplesHaveExpectedReports(string fileName, string serial, string part, string outcomes, int readings)
        {
            string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", fileName));
            var reports = ConvertText(text);
            Assert.Equal(outcomes.Split(','), reports.Select(report => report.Status.ToString()));
            Assert.Equal(readings, reports.Sum(report => report.AllSteps.OfType<NumericLimitStep>().Count()));
            Assert.All(reports, report =>
            {
                Assert.Equal(serial, report.SerialNumber);
                Assert.Equal(part, report.PartNumber);
                Assert.True(report.ExecutionTime > 0);
                Assert.All(report.AllSteps.OfType<NumericLimitStep>(), step =>
                {
                    Assert.Single(step.Tests);
                    Assert.Contains("Source:", step.ReportText);
                });
            });
            if (fileName == "legacy-pass.LOG")
                Assert.Equal(new[] { 1.2e9, 0.75, 12.5 }, reports[0].AllSteps.OfType<NumericLimitStep>().Select(step => step.Tests[0].NumericValue));
            if (fileName == "metadata-fail.LOG")
                Assert.Equal(2, reports[0].AllSteps.OfType<NumericLimitStep>().Count(step => step.Status == StepStatusType.Done));
            if (reports.Length == 2)
                Assert.True(reports[1].StartDateTime > reports[0].StartDateTime);
        }

        [Fact, Trait("TestMode", "ConvertAndValidate")]
        public void ConvertAndValidate_AllFiles() => RunAllFiles(TestMode.ConvertAndValidate);

        [Fact, Trait("TestMode", "ConvertAndUpload"), Trait("RequiresServer", "true")]
        public void ConvertAndUpload_AllFiles() => RunAllFiles(TestMode.ConvertAndUpload);
    }

    public sealed class ExternalArchiveFactAttribute : FactAttribute
    {
        public ExternalArchiveFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DITMCO_TEST_ARCHIVE")))
                Skip = "Requires an explicit local DITMCO_TEST_ARCHIVE path.";
        }
    }
}
