using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MapPackCore;

namespace MapPackCore.Tests;

public class ConverterTests
{
    static ConverterTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // All 4 directions end-to-end (in-memory & file-based)

    [Fact]
    public void ConvertsAllFourDirectionsEndToEndInMemoryAndOnDisk()
    {
        var (a2lBytes, binBytes) = BuildSampleA2lAndBin();

        // 1) A2L -> XDF (in-memory)
        ConversionResult a2lToXdf = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.A2l,
            InputBytes = a2lBytes,
            InputName = "sample.a2l",
            BinBytes = binBytes,
            OutputFormat = OutputFormat.Xdf,
        });

        Assert.True(a2lToXdf.IsSuccess, a2lToXdf.Error);
        Assert.NotNull(a2lToXdf.Summary);
        Assert.Equal(MapFormat.A2l, a2lToXdf.Summary!.SourceFormat);
        Assert.Equal(OutputFormat.Xdf, a2lToXdf.Summary.TargetFormat);
        Assert.Equal(Sha256Hex(a2lBytes), a2lToXdf.Summary.InputSha256);
        Assert.Equal(Sha256Hex(binBytes), a2lToXdf.Summary.BinSha256);
        Assert.Equal(Sha256Hex(a2lToXdf.OutputBytes), a2lToXdf.Summary.OutputSha256);
        Assert.Equal(4, a2lToXdf.Summary.MapsWritten);
        Assert.Equal(1, a2lToXdf.Summary.SkippedCount);
        Assert.Equal(1, a2lToXdf.Summary.RawShownCount);
        Assert.NotNull(a2lToXdf.Summary.A2lLayout);
        Assert.Equal("CONV/TEST/1", a2lToXdf.Summary.A2lLayout!.Epk);

        ReadResult xdfCheck = XdfCodec.Read(a2lToXdf.OutputBytes, binBytes.Length);
        Assert.True(xdfCheck.IsSuccess, xdfCheck.Error);
        Assert.Equal(4, xdfCheck.Pack!.Maps.Count);

        // 2) A2L -> KP (in-memory)
        ConversionResult a2lToKp = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.A2l,
            InputBytes = a2lBytes,
            InputName = "sample.a2l",
            BinBytes = binBytes,
            OutputFormat = OutputFormat.Kp292,
            KpNaming = KpNaming.DescriptionAsName,
        });

        Assert.True(a2lToKp.IsSuccess, a2lToKp.Error);
        Assert.NotNull(a2lToKp.Summary);
        Assert.Equal(MapFormat.A2l, a2lToKp.Summary!.SourceFormat);
        Assert.Equal(OutputFormat.Kp292, a2lToKp.Summary.TargetFormat);
        Assert.Equal(4, a2lToKp.Summary.MapsWritten);
        Assert.Equal(1, a2lToKp.Summary.SkippedCount);
        Assert.Equal(2, a2lToKp.Summary.EepromAxes);
        Assert.Equal(1, a2lToKp.Summary.FreeEditableAxes);

        ReadResult kpCheck = KpCodec.Read(a2lToKp.OutputBytes, binBytes.Length);
        Assert.True(kpCheck.IsSuccess, kpCheck.Error);
        Assert.Equal(4, kpCheck.Pack!.Maps.Count);
        Assert.Contains(kpCheck.Pack.Maps, m => m.Name == "Linear scalar" && m.Id == "VAL_SCALAR");

        // 3) KP -> XDF (in-memory)
        ConversionResult kpToXdf = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.Kp,
            InputBytes = a2lToKp.OutputBytes,
            InputName = "sample.kp",
            OutputFormat = OutputFormat.Xdf,
        });

        Assert.True(kpToXdf.IsSuccess, kpToXdf.Error);
        Assert.NotNull(kpToXdf.Summary);
        Assert.Equal(MapFormat.Kp, kpToXdf.Summary!.SourceFormat);
        Assert.Equal(OutputFormat.Xdf, kpToXdf.Summary.TargetFormat);
        Assert.Equal(4, kpToXdf.Summary.MapsWritten);
        Assert.Null(kpToXdf.Summary.BinSha256);

        ReadResult kpXdfCheck = XdfCodec.Read(kpToXdf.OutputBytes, binBytes.Length);
        Assert.True(kpXdfCheck.IsSuccess, kpXdfCheck.Error);
        Assert.Equal(4, kpXdfCheck.Pack!.Maps.Count);

        // 4) XDF -> KP (in-memory)
        ConversionResult xdfToKp = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.Xdf,
            InputBytes = a2lToXdf.OutputBytes,
            InputName = "sample.xdf",
            OutputFormat = OutputFormat.Kp292,
            KpNaming = KpNaming.AsIs,
        });

        Assert.True(xdfToKp.IsSuccess, xdfToKp.Error);
        Assert.NotNull(xdfToKp.Summary);
        Assert.Equal(MapFormat.Xdf, xdfToKp.Summary!.SourceFormat);
        Assert.Equal(OutputFormat.Kp292, xdfToKp.Summary.TargetFormat);
        Assert.Equal(4, xdfToKp.Summary.MapsWritten);

        ReadResult xdfKpCheck = KpCodec.Read(xdfToKp.OutputBytes, binBytes.Length);
        Assert.True(xdfKpCheck.IsSuccess, xdfKpCheck.Error);
        Assert.Equal(4, xdfKpCheck.Pack!.Maps.Count);

        // Verify cell values survive across all 4 conversions.
        MapEntry origScalar = xdfCheck.Pack.Maps.Single(m => m.Name == "VAL_SCALAR");
        MapEntry roundTrippedScalar = xdfKpCheck.Pack.Maps.Single(m => m.Name == "VAL_SCALAR");
        Assert.Equal(origScalar.TryReadPhysicalValues(binBytes), roundTrippedScalar.TryReadPhysicalValues(binBytes));

        // Now verify all 4 directions through Converter.ConvertFile on disk.
        using var temp = new TempDir();
        string a2lPath = temp.Write("ecu.a2l", a2lBytes);
        string binPath = temp.Write("ecu.bin", binBytes);
        string outXdf1 = temp.PathOf("from_a2l.xdf");
        string outKp1 = temp.PathOf("from_a2l.kp");
        string outXdf2 = temp.PathOf("from_kp.xdf");
        string outKp2 = temp.PathOf("from_xdf.kp");

        FileConversionResult f1 = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = outXdf1,
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.True(f1.IsSuccess, f1.Error);
        Assert.True(File.Exists(outXdf1));

        FileConversionResult f2 = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = outKp1,
            OutputFormat = OutputFormat.Kp292,
            KpNaming = KpNaming.DescriptionAsName,
        });
        Assert.True(f2.IsSuccess, f2.Error);
        Assert.True(File.Exists(outKp1));

        FileConversionResult f3 = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = outKp1,
            OutputPath = outXdf2,
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.True(f3.IsSuccess, f3.Error);
        Assert.True(File.Exists(outXdf2));

        FileConversionResult f4 = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = outXdf1,
            OutputPath = outKp2,
            OutputFormat = OutputFormat.Kp292,
        });
        Assert.True(f4.IsSuccess, f4.Error);
        Assert.True(File.Exists(outKp2));

        // No stray .tmp files left behind.
        Assert.Empty(Directory.GetFiles(temp.Dir, "*.tmp"));
    }

    // Path collision guards

    [Fact]
    public void RefusesPathCollisionsWithInputsReportAndTempFiles()
    {
        var (a2lBytes, binBytes) = BuildSampleA2lAndBin();
        using var temp = new TempDir();

        Directory.CreateDirectory(Path.Combine(temp.Dir, "sub"));
        string a2lPath = temp.Write("ecu.a2l", a2lBytes);
        string binPath = temp.Write("ecu.bin", binBytes);

        // Output equals input (via relative sub\.. traversal)
        FileConversionResult sameAsInput = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = Path.Combine(temp.Dir, "sub", "..", "ecu.a2l"),
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.False(sameAsInput.IsSuccess);
        Assert.Contains("input", sameAsInput.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(a2lBytes, File.ReadAllBytes(a2lPath));

        // Output equals input with different letter case on Windows
        if (OperatingSystem.IsWindows())
        {
            FileConversionResult sameCaseInsensitive = Converter.ConvertFile(new FileConversionRequest
            {
                InputPath = a2lPath,
                BinPath = binPath,
                OutputPath = temp.PathOf("ECU.A2L"),
                OutputFormat = OutputFormat.Xdf,
            });
            Assert.False(sameCaseInsensitive.IsSuccess);
            Assert.Contains("input", sameCaseInsensitive.Error!, StringComparison.OrdinalIgnoreCase);
        }

        // Output equals BIN file
        FileConversionResult sameAsBin = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = binPath,
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.False(sameAsBin.IsSuccess);
        Assert.Contains("input", sameAsBin.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(binBytes, File.ReadAllBytes(binPath));

        // Output equals report file
        string outPath = temp.PathOf("out.xdf");
        FileConversionResult sameAsReport = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = outPath,
            ReportPath = outPath,
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.False(sameAsReport.IsSuccess);
        Assert.Contains("two outputs", sameAsReport.Error!, StringComparison.OrdinalIgnoreCase);

        // Windows-specific collision bypasses: extended \\?\ prefix and directory/ancestor junctions
        if (OperatingSystem.IsWindows())
        {
            string extendedInput = @"\\?\" + Path.GetFullPath(a2lPath);
            FileConversionResult extendedCollision = Converter.ConvertFile(new FileConversionRequest
            {
                InputPath = a2lPath,
                BinPath = binPath,
                OutputPath = extendedInput,
                OutputFormat = OutputFormat.Xdf,
            });
            Assert.False(extendedCollision.IsSuccess);
            Assert.Contains("input", extendedCollision.Error!, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(a2lBytes, File.ReadAllBytes(a2lPath));

            string realDir = Path.Combine(temp.Dir, "real");
            string realSub = Path.Combine(realDir, "sub");
            string linkDir = Path.Combine(temp.Dir, "link");
            Directory.CreateDirectory(realSub);
            CreateDirectoryJunction(linkDir, realDir);
            try
            {
                string realA2l = Path.Combine(realDir, "ecu.a2l");
                File.WriteAllBytes(realA2l, a2lBytes);

                // Direct junction pointing to input file
                FileConversionResult junctionInput = Converter.ConvertFile(new FileConversionRequest
                {
                    InputPath = realA2l,
                    BinPath = binPath,
                    OutputPath = Path.Combine(linkDir, "ecu.a2l"),
                    OutputFormat = OutputFormat.Xdf,
                });
                Assert.False(junctionInput.IsSuccess);
                Assert.Contains("input", junctionInput.Error!, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(a2lBytes, File.ReadAllBytes(realA2l));

                // Ancestor junction aliasing output and report paths (neither file exists yet)
                FileConversionResult ancestorJunction = Converter.ConvertFile(new FileConversionRequest
                {
                    InputPath = realA2l,
                    BinPath = binPath,
                    OutputPath = Path.Combine(linkDir, "sub", "out.xdf"),
                    ReportPath = Path.Combine(realSub, "out.xdf"),
                    OutputFormat = OutputFormat.Xdf,
                });
                Assert.False(ancestorJunction.IsSuccess);
                Assert.Contains("two outputs", ancestorJunction.Error!, StringComparison.OrdinalIgnoreCase);
                Assert.False(File.Exists(Path.Combine(realSub, "out.xdf")));
            }
            finally
            {
                if (Directory.Exists(linkDir))
                    Directory.Delete(linkDir);
            }
        }

        // Unique temp filenames allow outputs alongside .tmp report or .tmp input files without collision.
        FileConversionResult reportWithTmpSuffix = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = outPath,
            ReportPath = outPath + ".tmp",
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.True(reportWithTmpSuffix.IsSuccess, reportWithTmpSuffix.Error);
        Assert.True(File.Exists(outPath));
        Assert.True(File.Exists(outPath + ".tmp"));

        string weirdInput = temp.Write("target.xdf.tmp", a2lBytes);
        string targetOut = temp.PathOf("target.xdf");
        FileConversionResult inputWithTmpSuffix = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = weirdInput,
            InputFormatOverride = MapFormat.A2l,
            BinPath = binPath,
            OutputPath = targetOut,
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.True(inputWithTmpSuffix.IsSuccess, inputWithTmpSuffix.Error);
        Assert.Equal(a2lBytes, File.ReadAllBytes(weirdInput));
        Assert.True(File.Exists(targetOut));
    }

    [Fact]
    public void RefusesWindowsDevicePrefixCollisions()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var (a2lBytes, binBytes) = BuildSampleA2lAndBin();
        using var temp = new TempDir();

        string a2lPath = temp.Write("ecu.a2l", a2lBytes);
        string binPath = temp.Write("ecu.bin", binBytes);
        string outPath = temp.PathOf("out.xdf");

        string fullA2l = Path.GetFullPath(a2lPath);
        string fullBin = Path.GetFullPath(binPath);
        string fullOut = Path.GetFullPath(outPath);

        string[] a2lAliases =
        [
            @"\\.\" + fullA2l,
            "//./" + fullA2l.Replace('\\', '/'),
        ];
        foreach (string alias in a2lAliases)
        {
            FileConversionResult res = Converter.ConvertFile(new FileConversionRequest
            {
                InputPath = a2lPath,
                BinPath = binPath,
                OutputPath = alias,
                OutputFormat = OutputFormat.Xdf,
            });
            Assert.False(res.IsSuccess);
            Assert.Contains("input", res.Error!, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(a2lBytes, File.ReadAllBytes(a2lPath));
        }

        string[] binAliases =
        [
            @"\\.\" + fullBin,
            "//./" + fullBin.Replace('\\', '/'),
        ];
        foreach (string alias in binAliases)
        {
            FileConversionResult res = Converter.ConvertFile(new FileConversionRequest
            {
                InputPath = a2lPath,
                BinPath = binPath,
                OutputPath = alias,
                OutputFormat = OutputFormat.Xdf,
            });
            Assert.False(res.IsSuccess);
            Assert.Contains("input", res.Error!, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(binBytes, File.ReadAllBytes(binPath));
        }

        string[] outAliases =
        [
            @"\\.\" + fullOut,
            "//./" + fullOut.Replace('\\', '/'),
        ];
        foreach (string alias in outAliases)
        {
            FileConversionResult res = Converter.ConvertFile(new FileConversionRequest
            {
                InputPath = a2lPath,
                BinPath = binPath,
                OutputPath = outPath,
                ReportPath = alias,
                OutputFormat = OutputFormat.Xdf,
            });
            Assert.False(res.IsSuccess);
            Assert.Contains("two outputs", res.Error!, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(outPath));
        }
    }

    [Fact]
    public void RefusesWindowsVolumeGuidCollisions()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var (a2lBytes, binBytes) = BuildSampleA2lAndBin();
        using var temp = new TempDir();

        string a2lPath = temp.Write("ecu.a2l", a2lBytes);
        string binPath = temp.Write("ecu.bin", binBytes);
        string fullA2l = Path.GetFullPath(a2lPath);

        if (!TryGetVolumeGuidRoot(fullA2l, out string? volumeRoot, out string? driveRoot))
            return;

        string volumeA2l = volumeRoot + fullA2l[driveRoot.Length..];
        FileConversionResult inputCollision = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = volumeA2l,
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.False(inputCollision.IsSuccess);
        Assert.Contains("input", inputCollision.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(a2lBytes, File.ReadAllBytes(a2lPath));

        string outPath = temp.PathOf("vol_out.xdf");
        string fullOut = Path.GetFullPath(outPath);
        string volumeOut = volumeRoot + fullOut[driveRoot.Length..];
        FileConversionResult reportCollision = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = outPath,
            ReportPath = volumeOut,
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.False(reportCollision.IsSuccess);
        Assert.Contains("two outputs", reportCollision.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(outPath));
    }

    [Fact]
    public void WritesValid219CharOutputFilenameAtomically()
    {
        var (a2lBytes, binBytes) = BuildSampleA2lAndBin();
        using var temp = new TempDir();

        string a2lPath = temp.Write("ecu.a2l", a2lBytes);
        string binPath = temp.Write("ecu.bin", binBytes);
        string longName = new string('a', 215) + ".xdf";
        Assert.Equal(219, longName.Length);

        string longOutPath = temp.PathOf(longName);
        FileConversionResult res = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = longOutPath,
            OutputFormat = OutputFormat.Xdf,
        });

        Assert.True(res.IsSuccess, res.Error);
        Assert.True(File.Exists(longOutPath));
        ReadResult readBack = XdfCodec.Read(File.ReadAllBytes(longOutPath), binBytes.Length);
        Assert.True(readBack.IsSuccess, readBack.Error);
        Assert.Empty(Directory.GetFiles(temp.Dir, "*.tmp"));
    }

    [Fact]
    public void RejectsTrailingDirectorySeparatorWithoutCreatingDirectory()
    {
        var (a2lBytes, binBytes) = BuildSampleA2lAndBin();
        using var temp = new TempDir();

        string a2lPath = temp.Write("ecu.a2l", a2lBytes);
        string binPath = temp.Write("ecu.bin", binBytes);
        string missingDir = temp.PathOf("trailing_sep_dir");

        FileConversionResult res = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = missingDir + Path.DirectorySeparatorChar,
            OutputFormat = OutputFormat.Xdf,
        });

        Assert.False(res.IsSuccess);
        Assert.Contains("directory", res.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(missingDir));
        Assert.False(File.Exists(missingDir));

        if (OperatingSystem.IsWindows())
        {
            string missingSlashDir = temp.PathOf("trailing_alt_sep_dir");
            FileConversionResult altRes = Converter.ConvertFile(new FileConversionRequest
            {
                InputPath = a2lPath,
                BinPath = binPath,
                OutputPath = missingSlashDir + '/',
                OutputFormat = OutputFormat.Xdf,
            });

            Assert.False(altRes.IsSuccess);
            Assert.Contains("directory", altRes.Error!, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(missingSlashDir));
            Assert.False(File.Exists(missingSlashDir));
        }
    }

    [Fact]
    public void FailingReportPathPreservesPreExistingOutputAndReturnsReportError()
    {
        var (a2lBytes, binBytes) = BuildSampleA2lAndBin();
        using var temp = new TempDir();

        string a2lPath = temp.Write("ecu.a2l", a2lBytes);
        string binPath = temp.Write("ecu.bin", binBytes);
        byte[] sentinel = "KEEP-EXISTING-OUTPUT"u8.ToArray();
        string existingOutPath = temp.Write("existing.xdf", sentinel);

        // 1) ReportPath points to an existing directory.
        string existingReportDir = temp.PathOf("existing_report_dir");
        Directory.CreateDirectory(existingReportDir);

        FileConversionResult dirReport = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = existingOutPath,
            ReportPath = existingReportDir,
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.False(dirReport.IsSuccess);
        Assert.Contains("report", dirReport.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("output file", dirReport.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(sentinel, File.ReadAllBytes(existingOutPath));
        Assert.Empty(Directory.GetFiles(temp.Dir, "*.tmp"));

        // 2) ReportPath nested under OutputPath.
        FileConversionResult nestedReport = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = existingOutPath,
            ReportPath = Path.Combine(existingOutPath, "report.json"),
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.False(nestedReport.IsSuccess);
        Assert.Contains("report", nestedReport.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("output file", nestedReport.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(sentinel, File.ReadAllBytes(existingOutPath));
        Assert.Empty(Directory.GetFiles(temp.Dir, "*.tmp"));

        // 3) ReportPath fails during temp staging (parent is another existing file): staged output is rolled back.
        string blockerFile = temp.Write("blocker.file", [0x01]);
        FileConversionResult stagedFailure = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = existingOutPath,
            ReportPath = Path.Combine(blockerFile, "report.json"),
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.False(stagedFailure.IsSuccess);
        Assert.Contains("Could not write report file", stagedFailure.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(sentinel, File.ReadAllBytes(existingOutPath));
        Assert.Empty(Directory.GetFiles(temp.Dir, "*.tmp"));
    }

    [Fact]
    public void JsonReportRecordsNormalizedFilenameForTrailingDotOutputPath()
    {
        var (a2lBytes, binBytes) = BuildSampleA2lAndBin();
        using var temp = new TempDir();

        string a2lPath = temp.Write("ecu.a2l", a2lBytes);
        string binPath = temp.Write("ecu.bin", binBytes);
        string dottedOutPath = temp.PathOf("out.kp.");
        string reportPath = temp.PathOf("out.kp.report.json");

        FileConversionResult res = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = dottedOutPath,
            ReportPath = reportPath,
            OutputFormat = OutputFormat.Kp292,
        });

        Assert.True(res.IsSuccess, res.Error);
        Assert.NotNull(res.OutputPath);

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(reportPath, Encoding.UTF8));
        string? recordedOutputFile = doc.RootElement.GetProperty("outputFile").GetString();
        Assert.Equal(Path.GetFileName(res.OutputPath!), recordedOutputFile);

        if (OperatingSystem.IsWindows())
            Assert.Equal("out.kp", recordedOutputFile);
    }

    [Fact]
    public async Task ConcurrentConvertFileToSameOutputSucceedsWithoutTempCollision()
    {
        var (a2lBytes, binBytes) = BuildSampleA2lAndBin();
        using var temp = new TempDir();

        string a2lPath = temp.Write("ecu.a2l", a2lBytes);
        string binPath = temp.Write("ecu.bin", binBytes);
        string outPath = temp.PathOf("shared_out.xdf");

        for (int round = 0; round < 5; round++)
        {
            using var barrier = new Barrier(4);
            Task<FileConversionResult>[] tasks = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                barrier.SignalAndWait();
                return Converter.ConvertFile(new FileConversionRequest
                {
                    InputPath = a2lPath,
                    BinPath = binPath,
                    OutputPath = outPath,
                    OutputFormat = OutputFormat.Xdf,
                });
            })).ToArray();

            FileConversionResult[] results = await Task.WhenAll(tasks);
            foreach (FileConversionResult result in results)
                Assert.True(result.IsSuccess, result.Error);
        }

        Assert.True(File.Exists(outPath));
        Assert.Empty(Directory.GetFiles(temp.Dir, "*.tmp"));
    }

    [Fact]
    public void EmptyZeroByteBinIsValidatedNotIgnored()
    {
        byte[] sizedXdf = Encoding.UTF8.GetBytes("""
            <XDFFORMAT version="1.80">
              <XDFHEADER>
                <REGION type="0xFFFFFFFF" startaddress="0x0" size="0x200" />
                <BASEOFFSET offset="0" subtract="0" />
                <DEFAULTS datasizeinbits="8" sigdigits="2" outputtype="1" signed="0" lsbfirst="1" float="0" />
              </XDFHEADER>
              <XDFCONSTANT uniqueid="0x1">
                <title>TestConst</title>
                <EMBEDDEDDATA mmedtypeflags="0x02" mmedaddress="0x10" mmedelementsizebits="8" />
                <MATH equation="X"><VAR id="X" /></MATH>
              </XDFCONSTANT>
            </XDFFORMAT>
            """);

        ConversionResult inMem = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.Xdf,
            InputBytes = sizedXdf,
            InputName = "sized.xdf",
            BinBytes = Array.Empty<byte>(),
            OutputFormat = OutputFormat.Kp292,
        });
        Assert.False(inMem.IsSuccess);
        Assert.Contains("0 bytes", inMem.Error!, StringComparison.OrdinalIgnoreCase);

        using var temp = new TempDir();
        string xdfPath = temp.Write("sized.xdf", sizedXdf);
        string emptyBinPath = temp.Write("empty.bin", []);
        string outPath = temp.PathOf("out.kp");
        string reportPath = temp.PathOf("out.kp.report.json");

        FileConversionResult onDisk = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = xdfPath,
            BinPath = emptyBinPath,
            OutputPath = outPath,
            ReportPath = reportPath,
            OutputFormat = OutputFormat.Kp292,
        });
        Assert.False(onDisk.IsSuccess);
        Assert.Contains("0 bytes", onDisk.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(outPath));
        Assert.False(File.Exists(reportPath));

        // 0-byte BIN passed to A2L fails with empty BIN error instead of missing-BIN prompt.
        var (a2lBytes, _) = BuildSampleA2lAndBin();
        ConversionResult a2lEmptyBin = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.A2l,
            InputBytes = a2lBytes,
            InputName = "ecu.a2l",
            BinBytes = Array.Empty<byte>(),
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.False(a2lEmptyBin.IsSuccess);
        Assert.Contains("empty", a2lEmptyBin.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WriteXdfSummaryReflectsDowngradedAxes()
    {
        // 1) DataAxis downgraded to IndexAxis (erased flash NaN in F32Lo axis)
        var pack = new MapPack
        {
            SourceFormat = MapFormat.Kp,
            BinSize = 0x100,
            Maps =
            [
                new MapEntry
                {
                    Index = 0,
                    Name = "NaNFloatAxisCurve",
                    Shape = Shape.Curve,
                    Offset = 0x10,
                    Rows = 1,
                    Cols = 2,
                    Cell = CellType.U8,
                    Signed = false,
                    Scale = LinearScale.Identity,
                    X = new DataAxis(0x20, CellType.F32Lo, signed: true, count: 2, LinearScale.Identity, unit: "rpm", decimals: 1),
                },
            ],
            TotalItemsSeen = 1,
        };

        KpWriteResult kp = KpCodec.Write292(pack, new KpWriteOptions("AxisDowngrade", 0x100));
        Assert.True(kp.IsSuccess, kp.Error);

        byte[] kpBin = new byte[0x100];
        kpBin.AsSpan(0x20, 8).Fill(0xFF); // IEEE-754 NaN -> downgrades to plain index axis

        ConversionResult kpToXdf = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.Kp,
            InputBytes = kp.Bytes,
            InputName = "axes.kp",
            BinBytes = kpBin,
            OutputFormat = OutputFormat.Xdf,
        });

        Assert.True(kpToXdf.IsSuccess, kpToXdf.Error);
        Assert.Equal(0, kpToXdf.Summary!.EepromAxes);
        Assert.Equal(0, kpToXdf.Summary.FreeEditableAxes);
        Assert.Equal(1, kpToXdf.Summary.IndexAxes);

        // 2) DataAxis downgraded to LabelAxis (A2L INDEX_DECR reversed axis evaluated via VerifyBin)
        byte[] a2lBin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK/REV/1").CopyTo(a2lBin, 0x10);
        a2lBin[0x100] = 2;  // count
        a2lBin[0x101] = 10; // axis[0]
        a2lBin[0x102] = 20; // axis[1]
        a2lBin[0x103] = 50; // val[0]
        a2lBin[0x104] = 60; // val[1]

        const string revA2l = """
            ASAP2_VERSION 1 61
            /begin PROJECT RevAxis ""
              /begin MODULE ECU ""
                /begin MOD_COMMON ""
                  BYTE_ORDER MSB_LAST
                /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK/REV/1"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal  "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin COMPU_METHOD CM_ID "" IDENTICAL "%4.0" "rpm" /end COMPU_METHOD
                /begin RECORD_LAYOUT RL_REV
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X 2 UBYTE INDEX_DECR DIRECT
                  FNC_VALUES 3 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin CHARACTERISTIC CRV_REV "Reversed curve" CURVE 0x80000100 RL_REV 0 CM_ID 0 255
                  /begin AXIS_DESCR STD_AXIS NO_INPUT_QUANTITY CM_ID 2 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        ConversionResult a2lToXdf = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.A2l,
            InputBytes = Encoding.Latin1.GetBytes(revA2l),
            InputName = "rev.a2l",
            BinBytes = a2lBin,
            OutputFormat = OutputFormat.Xdf,
        });

        Assert.True(a2lToXdf.IsSuccess, a2lToXdf.Error);
        Assert.Equal(0, a2lToXdf.Summary!.EepromAxes);
        Assert.Equal(1, a2lToXdf.Summary.FreeEditableAxes);
        Assert.Equal(0, a2lToXdf.Summary.IndexAxes);
    }

    [Fact]
    public void AggregatesPerMapNotesIntoConversionResult()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK/NOTE/1").CopyTo(bin, 0x10);
        bin[0x100] = 10;
        bin[0x101] = 20;

        const string a2l = """
            ASAP2_VERSION 1 61
            /begin PROJECT NoteDemo ""
              /begin MODULE ECU ""
                /begin MOD_COMMON ""
                  BYTE_ORDER MSB_LAST
                /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK/NOTE/1"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal  "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin COMPU_METHOD CM_ID "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin RECORD_LAYOUT RL_U8 FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin CHARACTERISTIC VAL_RO_1 "Read-only 1" VALUE 0x80000100 RL_U8 0 CM_ID 0 255
                  READ_ONLY
                /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_RO_2 "Read-only 2" VALUE 0x80000101 RL_U8 0 CM_ID 0 255
                  READ_ONLY
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        byte[] a2lBytes = Encoding.Latin1.GetBytes(a2l);

        ConversionResult toXdf = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.A2l,
            InputBytes = a2lBytes,
            InputName = "notes.a2l",
            BinBytes = bin,
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.True(toXdf.IsSuccess, toXdf.Error);
        Assert.Contains("2 map(s): Marked READ_ONLY in A2L.", toXdf.Notes);

        ConversionResult toKp = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.A2l,
            InputBytes = a2lBytes,
            InputName = "notes.a2l",
            BinBytes = bin,
            OutputFormat = OutputFormat.Kp292,
        });
        Assert.True(toKp.IsSuccess, toKp.Error);
        Assert.Contains("2 map(s): Marked READ_ONLY in A2L.", toKp.Notes);
    }

    // Optional JSON report generation

    [Fact]
    public void WritesValidJsonReportWithExpectedHashesCountsAndLayout()
    {
        var (a2lBytes, binBytes) = BuildSampleA2lAndBin();
        using var temp = new TempDir();

        string a2lPath = temp.Write("ecu.a2l", a2lBytes);
        string binPath = temp.Write("ecu.bin", binBytes);
        string outPath = temp.PathOf("ecu.kp");
        string reportPath = temp.PathOf("ecu.kp.report.json");

        FileConversionResult res = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = binPath,
            OutputPath = outPath,
            ReportPath = reportPath,
            OutputFormat = OutputFormat.Kp292,
            KpNaming = KpNaming.DescriptionAsName,
        });

        Assert.True(res.IsSuccess, res.Error);
        Assert.True(File.Exists(outPath));
        Assert.True(File.Exists(reportPath));
        Assert.Equal(Path.GetFullPath(reportPath), res.ReportPath);

        string jsonText = File.ReadAllText(reportPath, Encoding.UTF8);
        using JsonDocument doc = JsonDocument.Parse(jsonText);
        JsonElement root = doc.RootElement;

        Assert.Equal("A2l", root.GetProperty("sourceFormat").GetString());
        Assert.Equal("Kp292", root.GetProperty("targetFormat").GetString());
        Assert.Equal(Sha256Hex(a2lBytes), root.GetProperty("inputSha256").GetString());
        Assert.Equal(Sha256Hex(binBytes), root.GetProperty("binSha256").GetString());
        Assert.Equal(Sha256Hex(File.ReadAllBytes(outPath)), root.GetProperty("outputSha256").GetString());
        Assert.Equal(4, root.GetProperty("mapsWritten").GetInt32());
        Assert.Equal(1, root.GetProperty("skippedCount").GetInt32());
        Assert.Equal(1, root.GetProperty("rawShownCount").GetInt32());
        Assert.Equal(2, root.GetProperty("eepromAxes").GetInt32());
        Assert.Equal(1, root.GetProperty("freeEditableAxes").GetInt32());

        JsonElement layout = root.GetProperty("a2lLayout");
        Assert.Equal("0x80000000", layout.GetProperty("romBase").GetString());
        Assert.Equal("0x80000200", layout.GetProperty("romEnd").GetString());
        Assert.Equal("CONV/TEST/1", layout.GetProperty("epk").GetString());
        Assert.False(layout.GetProperty("isBigEndian").GetBoolean());

        JsonElement segs = layout.GetProperty("calibrationSegments");
        Assert.Equal(1, segs.GetArrayLength());
        Assert.Equal("0x80000100", segs[0].GetProperty("start").GetString());
        Assert.Equal("0x80000200", segs[0].GetProperty("end").GetString());

        JsonElement skipped = root.GetProperty("skipped");
        Assert.Equal(1, skipped.GetArrayLength());
        Assert.Equal("VAL_SKIP", skipped[0].GetProperty("name").GetString());
    }

    // Missing BIN, sizeless XDF, and unsupported directions

    [Fact]
    public void MissingBinForA2lAndUnsupportedDirectionsReturnClearErrors()
    {
        var (a2lBytes, binBytes) = BuildSampleA2lAndBin();

        // Missing BIN for A2L (in-memory)
        ConversionResult missingBin = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.A2l,
            InputBytes = a2lBytes,
            InputName = "ecu.a2l",
            BinBytes = null,
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.False(missingBin.IsSuccess);
        Assert.True(missingBin.NeedsBin);
        Assert.Contains("BIN", missingBin.Error!, StringComparison.OrdinalIgnoreCase);

        // Missing BIN for A2L (file-based)
        using var temp = new TempDir();
        string a2lPath = temp.Write("ecu.a2l", a2lBytes);
        FileConversionResult missingBinFile = Converter.ConvertFile(new FileConversionRequest
        {
            InputPath = a2lPath,
            BinPath = null,
            OutputPath = temp.PathOf("ecu.xdf"),
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.False(missingBinFile.IsSuccess);
        Assert.True(missingBinFile.NeedsBin);
        Assert.False(File.Exists(temp.PathOf("ecu.xdf")));

        // Unsupported same-format XDF -> XDF
        byte[] minimalXdf = Encoding.UTF8.GetBytes("""
            <XDFFORMAT version="1.80">
              <XDFHEADER>
                <REGION type="0xFFFFFFFF" startaddress="0x0" size="0x100" />
              </XDFHEADER>
            </XDFFORMAT>
            """);
        ConversionResult xdfToXdf = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.Xdf,
            InputBytes = minimalXdf,
            InputName = "a.xdf",
            OutputFormat = OutputFormat.Xdf,
        });
        Assert.False(xdfToXdf.IsSuccess);
        Assert.Contains("already", xdfToXdf.Error!, StringComparison.OrdinalIgnoreCase);

        // Unsupported same-format KP -> KP
        ConversionResult a2lToKp = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.A2l,
            InputBytes = a2lBytes,
            InputName = "ecu.a2l",
            BinBytes = binBytes,
            OutputFormat = OutputFormat.Kp292,
        });
        Assert.True(a2lToKp.IsSuccess, a2lToKp.Error);

        ConversionResult kpToKp = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.Kp,
            InputBytes = a2lToKp.OutputBytes,
            InputName = "ecu.kp",
            OutputFormat = OutputFormat.Kp292,
        });
        Assert.False(kpToKp.IsSuccess);
        Assert.Contains("already", kpToKp.Error!, StringComparison.OrdinalIgnoreCase);

        // Rare XDF with no <REGION size> targeting KP292 prompts for BIN, then succeeds once BIN is supplied
        byte[] sizelessXdf = Encoding.UTF8.GetBytes("""
            <XDFFORMAT version="1.80">
              <XDFHEADER>
                <deftitle>Sizeless</deftitle>
                <BASEOFFSET offset="0" subtract="0" />
                <DEFAULTS datasizeinbits="8" sigdigits="2" outputtype="1" signed="0" lsbfirst="1" float="0" />
              </XDFHEADER>
              <XDFCONSTANT uniqueid="0x1">
                <title>TestConst</title>
                <EMBEDDEDDATA mmedtypeflags="0x02" mmedaddress="0x10" mmedelementsizebits="8" />
                <MATH equation="X"><VAR id="X" /></MATH>
              </XDFCONSTANT>
            </XDFFORMAT>
            """);

        ConversionResult noSizeFail = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.Xdf,
            InputBytes = sizelessXdf,
            InputName = "nosize.xdf",
            OutputFormat = OutputFormat.Kp292,
        });
        Assert.False(noSizeFail.IsSuccess);
        Assert.True(noSizeFail.NeedsBin);

        ConversionResult noSizeWithBin = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.Xdf,
            InputBytes = sizelessXdf,
            InputName = "nosize.xdf",
            BinBytes = binBytes,
            OutputFormat = OutputFormat.Kp292,
        });
        Assert.True(noSizeWithBin.IsSuccess, noSizeWithBin.Error);
        Assert.Equal(1, noSizeWithBin.Summary!.MapsWritten);
    }

    private static (byte[] A2lBytes, byte[] BinBytes) BuildSampleA2lAndBin()
    {
        byte[] bin = new byte[0x200];

        // EPK at 0x80000010 (offset 0x10)
        Encoding.Latin1.GetBytes("CONV/TEST/1").CopyTo(bin, 0x10);

        // 0x80000100: VAL_SCALAR (UWORD = 200 -> 200 * 0.5 - 10 = 90.0 Nm)
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x100, 2), 200);

        // 0x80000110: CRV_STD (UBYTE count=3, 3 UBYTE X pts [10,20,30], 3 UBYTE vals [4,5,6])
        bin[0x110] = 3;
        bin[0x111] = 10;
        bin[0x112] = 20;
        bin[0x113] = 30;
        bin[0x114] = 4;
        bin[0x115] = 5;
        bin[0x116] = 6;

        // 0x80000120: MAP_MIX (ROW_DIR, STD_AXIS X count=2 UBYTE, FIX_AXIS_PAR_DIST Y 0 100 2, 4 UBYTE vals)
        bin[0x120] = 2;
        bin[0x121] = 50;
        bin[0x122] = 100;
        bin[0x123] = 11;
        bin[0x124] = 12;
        bin[0x125] = 21;
        bin[0x126] = 22;

        // 0x80000130: VAL_VERB (TAB_VERB -> raw-shown)
        bin[0x130] = 1;

        // 0x80000132: VAL_SKIP (partial BIT_MASK -> skipped)
        bin[0x132] = 0x05;

        const string a2l = """
            ASAP2_VERSION 1 61
            /begin PROJECT ConverterDemo "Converter tests"
              /begin MODULE ECU ""
                /begin MOD_COMMON ""
                  BYTE_ORDER MSB_LAST
                  ALIGNMENT_BYTE 1
                  ALIGNMENT_WORD 2
                  ALIGNMENT_LONG 4
                /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "CONV/TEST/1"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1
                  /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1
                  /end MEMORY_SEGMENT
                /end MOD_PAR

                /begin COMPU_METHOD CM_LIN "" RAT_FUNC "%6.2" "Nm"
                  COEFFS 0 2 20 0 0 1
                /end COMPU_METHOD

                /begin COMPU_METHOD CM_ID "" IDENTICAL "%4.0" "rpm"
                /end COMPU_METHOD

                /begin COMPU_METHOD CM_VERB "" TAB_VERB "%4.0" ""
                  COMPU_TAB_REF TV_FLAG
                /end COMPU_METHOD
                /begin COMPU_VTAB TV_FLAG "" TAB_VERB 2
                  0 "OFF"
                  1 "ON"
                /end COMPU_VTAB

                /begin RECORD_LAYOUT RL_UWORD
                  FNC_VALUES 1 UWORD ROW_DIR DIRECT
                /end RECORD_LAYOUT

                /begin RECORD_LAYOUT RL_UBYTE
                  FNC_VALUES 1 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT

                /begin RECORD_LAYOUT RL_CRV_U8
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X 2 UBYTE INDEX_INCR DIRECT
                  FNC_VALUES 3 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT

                /begin RECORD_LAYOUT RL_MAP_STD_X
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X 2 UBYTE INDEX_INCR DIRECT
                  FNC_VALUES 3 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT

                /begin CHARACTERISTIC VAL_SCALAR "Linear scalar" VALUE 0x80000100 RL_UWORD 0 CM_LIN -10 1000
                /end CHARACTERISTIC

                /begin CHARACTERISTIC CRV_STD "Standard curve" CURVE 0x80000110 RL_CRV_U8 0 CM_ID 0 255
                  /begin AXIS_DESCR STD_AXIS NO_INPUT_QUANTITY CM_ID 3 0 255
                  /end AXIS_DESCR
                /end CHARACTERISTIC

                /begin CHARACTERISTIC MAP_MIX "Mixed axis map" MAP 0x80000120 RL_MAP_STD_X 0 CM_ID 0 255
                  /begin AXIS_DESCR STD_AXIS NO_INPUT_QUANTITY CM_ID 2 0 255
                  /end AXIS_DESCR
                  /begin AXIS_DESCR FIX_AXIS NO_INPUT_QUANTITY CM_ID 2 0 100
                    FIX_AXIS_PAR_DIST 0 100 2
                  /end AXIS_DESCR
                /end CHARACTERISTIC

                /begin CHARACTERISTIC VAL_VERB "Status flag" VALUE 0x80000130 RL_UBYTE 0 CM_VERB 0 1
                /end CHARACTERISTIC

                /begin CHARACTERISTIC VAL_SKIP "Bitfield flag" VALUE 0x80000132 RL_UBYTE 0 CM_ID 0 15
                  BIT_MASK 0x0F
                /end CHARACTERISTIC

                /begin FUNCTION Fueling "Fueling group"
                  /begin DEF_CHARACTERISTIC
                    VAL_SCALAR
                    CRV_STD
                    MAP_MIX
                  /end DEF_CHARACTERISTIC
                /end FUNCTION
              /end MODULE
            /end PROJECT
            """;

        return (Encoding.Latin1.GetBytes(a2l), bin);
    }

    private static void CreateDirectoryJunction(string linkPath, string targetPath)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using Process proc = Process.Start(psi)!;
        proc.WaitForExit(5000);
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"mklink /J failed: {proc.StandardError.ReadToEnd()}");
    }

    private static bool TryGetVolumeGuidRoot(
        string fullPath,
        [NotNullWhen(true)] out string? volumeRoot,
        [NotNullWhen(true)] out string? driveRoot)
    {
        volumeRoot = null;
        driveRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(driveRoot) || !driveRoot.EndsWith('\\'))
            return false;

        try
        {
            char[] buf = new char[128];
            if (!GetVolumeNameForVolumeMountPointW(driveRoot, buf, (uint)buf.Length))
                return false;

            int nul = Array.IndexOf(buf, '\0');
            string candidate = nul >= 0 ? new string(buf, 0, nul) : new string(buf);
            if (!candidate.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) ||
                !candidate.EndsWith('\\'))
            {
                return false;
            }

            volumeRoot = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(
        string lpszVolumeMountPoint,
        [Out] char[] lpszVolumeName,
        uint cchBufferLength);

    private static string Sha256Hex(byte[] bytes)
    {
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }

    private sealed class TempDir : IDisposable
    {
        public string Dir { get; }

        public TempDir()
        {
            Dir = Path.Combine(Path.GetTempPath(), $"MapPackConverterTests_{Guid.NewGuid():N}");
            Directory.CreateDirectory(Dir);
        }

        public string PathOf(string name) => Path.Combine(Dir, name);

        public string Write(string name, byte[] bytes)
        {
            string p = PathOf(name);
            File.WriteAllBytes(p, bytes);
            return p;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Dir))
                    Directory.Delete(Dir, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup races on Windows.
            }
        }
    }
}
