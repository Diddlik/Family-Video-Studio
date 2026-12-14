using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

/// <summary>Face visibility per moment, the general signal for choosing a camera that shows a face.</summary>
public sealed class FaceDetectorTests
{
    // Face box 100x120 at (0,0). Landmarks: right eye, left eye, nose, right and left mouth corner.
    private static DetectedFace Face(float rightEyeX, float leftEyeX, float noseX, float confidence = 0.9f, float height = 120) =>
        new(0, 0, 100, height, confidence, [rightEyeX, 45, leftEyeX, 45, noseX, 70, rightEyeX + 5, 95, leftEyeX - 5, 95]);

    [Fact]
    public void FrontalFace_ScoresHigh_ProfileScoresZero()
    {
        var frontal = Face(rightEyeX: 32, leftEyeX: 68, noseX: 52); // eyes 36 % apart, nose between them
        var profile = Face(rightEyeX: 60, leftEyeX: 72, noseX: 88); // eyes 12 % apart, nose outside

        Assert.True(FaceDetector.FaceScore([frontal], frameHeight: 360) > 0.8);
        Assert.Equal(0, FaceDetector.FaceScore([profile], frameHeight: 360));
    }

    [Fact]
    public void HalfTurnedFace_ScoresBetween()
    {
        var halfTurned = Face(rightEyeX: 40, leftEyeX: 62, noseX: 70); // eyes 22 % apart, nose near the left eye

        var score = FaceDetector.FaceScore([halfTurned], frameHeight: 360);

        Assert.InRange(score, 0.1, 0.6);
    }

    [Fact]
    public void BestFaceCounts_AndTinyOrNoFacesScoreLow()
    {
        var frontal = Face(32, 68, 52);
        var tiny = Face(32, 68, 52, height: 6);

        Assert.Equal(0, FaceDetector.FaceScore([], 360));
        Assert.Equal(FaceDetector.FaceScore([frontal], 360), FaceDetector.FaceScore([Face(60, 72, 88), frontal], 360));
        Assert.True(FaceDetector.FaceScore([tiny], 360) < 0.3);
    }

    [Fact]
    public void Decode_TurnsYuNetOutputIntoPixelBoxes()
    {
        // One grid cell (column 1, row 0) of stride 8 with a confident face.
        float[] cls = [0f, 0.9f], obj = [0f, 0.9f];
        float[] bbox = [0, 0, 0, 0, 0.5f, 0.5f, MathF.Log(4), MathF.Log(5)];
        var kps = new float[20];
        kps[10] = 0.25f; kps[11] = 0.25f;

        var face = Assert.Single(FaceDetector.Decode(cls, obj, bbox, kps, stride: 8, cols: 2, rows: 1));

        Assert.Equal(0.9f, face.Confidence, 3);
        Assert.Equal(32f, face.Width, 3);
        Assert.Equal(40f, face.Height, 3);
        Assert.Equal((1 + 0.5f) * 8 - 16, face.X, 3);
        Assert.Equal(10f, face.Landmarks[0], 3);
    }

    [Fact]
    public void SharedDetector_LoadsTheShippedModel_AndFindsNoFaceInAnEmptyImage()
    {
        var detector = FaceDetector.Shared;

        Assert.NotNull(detector);
        Assert.Empty(detector.Detect(new byte[640 * 360 * 3], 640, 360));
    }
}
