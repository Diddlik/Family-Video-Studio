using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace FamilyVideoStudio.Core;

/// <summary>A detected face in pixel coordinates. Landmarks: right eye, left eye, nose, right and left mouth corner (x, y each).</summary>
public sealed record DetectedFace(float X, float Y, float Width, float Height, float Confidence, float[] Landmarks);

/// <summary>
/// Local face detection with YuNet (OpenCV Zoo, MIT license, 2023mar) on ONNX Runtime. Runs offline; used by the
/// signal analysis to measure per camera and moment how well a face is visible.
/// </summary>
public sealed class FaceDetector : IDisposable
{
    private const float ScoreThreshold = 0.6f;
    private const float NmsThreshold = 0.3f;
    private static readonly int[] Strides = [8, 16, 32];
    private static readonly Lazy<FaceDetector?> SharedInstance = new(TryCreate);
    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly int _fixedWidth, _fixedHeight; // the 2023mar model expects 640x640; 0 = any size

    private FaceDetector(byte[] model)
    {
        var options = new SessionOptions { IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2) };
        _session = new InferenceSession(model, options);
        var input = _session.InputMetadata.First();
        _inputName = input.Key;
        var dims = input.Value.Dimensions;
        _fixedHeight = dims.Length == 4 && dims[2] > 0 ? dims[2] : 0;
        _fixedWidth = dims.Length == 4 && dims[3] > 0 ? dims[3] : 0;
    }

    /// <summary>The shared detector, or null if the model or ONNX Runtime is unavailable (analysis then runs without faces).</summary>
    public static FaceDetector? Shared => SharedInstance.Value;

    private static FaceDetector? TryCreate()
    {
        try
        {
            using var stream = typeof(FaceDetector).Assembly.GetManifestResourceStream("face_detection_yunet.onnx");
            if (stream is null) return null;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return new FaceDetector(ms.ToArray());
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or DllNotFoundException or TypeInitializationException or BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>Faces in a packed BGR24 image (at most 640 pixels wide and high for the shipped model).</summary>
    public IReadOnlyList<DetectedFace> Detect(ReadOnlySpan<byte> bgr, int width, int height)
    {
        var padW = _fixedWidth > 0 ? _fixedWidth : (width + 31) / 32 * 32;
        var padH = _fixedHeight > 0 ? _fixedHeight : (height + 31) / 32 * 32;
        if (width > padW || height > padH)
            throw new ArgumentException($"Das Bild ist größer als die Modelleingabe ({padW}x{padH}).");
        var input = new DenseTensor<float>([1, 3, padH, padW]);
        var data = input.Buffer.Span;
        var plane = padW * padH;
        for (var y = 0; y < height; y++)
        {
            var row = y * width * 3;
            var dst = y * padW;
            for (var x = 0; x < width; x++)
            {
                var src = row + x * 3;
                data[dst + x] = bgr[src];
                data[plane + dst + x] = bgr[src + 1];
                data[2 * plane + dst + x] = bgr[src + 2];
            }
        }

        using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_inputName, input)]);
        var byName = results.ToDictionary(r => r.Name, r => r.AsTensor<float>());
        var faces = new List<DetectedFace>();
        foreach (var stride in Strides)
        {
            faces.AddRange(Decode(
                byName[$"cls_{stride}"].ToArray(), byName[$"obj_{stride}"].ToArray(),
                byName[$"bbox_{stride}"].ToArray(), byName[$"kps_{stride}"].ToArray(),
                stride, padW / stride, padH / stride));
        }
        return Nms(faces.Where(f => f.X < width && f.Y < height).ToList());
    }

    /// <summary>YuNet 2023mar decoding as in OpenCV's FaceDetectorYN, for one stride.</summary>
    internal static IEnumerable<DetectedFace> Decode(float[] cls, float[] obj, float[] bbox, float[] kps, int stride, int cols, int rows)
    {
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                var idx = r * cols + c;
                var score = MathF.Sqrt(Math.Clamp(cls[idx], 0f, 1f) * Math.Clamp(obj[idx], 0f, 1f));
                if (score < ScoreThreshold) continue;
                var cx = (c + bbox[idx * 4]) * stride;
                var cy = (r + bbox[idx * 4 + 1]) * stride;
                var w = MathF.Exp(bbox[idx * 4 + 2]) * stride;
                var h = MathF.Exp(bbox[idx * 4 + 3]) * stride;
                var landmarks = new float[10];
                for (var n = 0; n < 5; n++)
                {
                    landmarks[2 * n] = (kps[idx * 10 + 2 * n] + c) * stride;
                    landmarks[2 * n + 1] = (kps[idx * 10 + 2 * n + 1] + r) * stride;
                }
                yield return new DetectedFace(cx - w / 2, cy - h / 2, w, h, score, landmarks);
            }
        }
    }

    private static List<DetectedFace> Nms(List<DetectedFace> faces)
    {
        var kept = new List<DetectedFace>();
        foreach (var face in faces.OrderByDescending(f => f.Confidence))
        {
            if (kept.All(k => IoU(k, face) < NmsThreshold)) kept.Add(face);
        }
        return kept;
    }

    private static float IoU(DetectedFace a, DetectedFace b)
    {
        var x1 = Math.Max(a.X, b.X);
        var y1 = Math.Max(a.Y, b.Y);
        var x2 = Math.Min(a.X + a.Width, b.X + b.Width);
        var y2 = Math.Min(a.Y + a.Height, b.Y + b.Height);
        var inter = Math.Max(0, x2 - x1) * Math.Max(0, y2 - y1);
        var union = a.Width * a.Height + b.Width * b.Height - inter;
        return union > 0 ? inter / union : 0;
    }

    /// <summary>
    /// How well a face is visible, 0..1: the best face by confidence, frontality and size. Frontality comes from
    /// the landmarks: in a profile the eyes move together and the nose leaves the middle between them.
    /// </summary>
    public static double FaceScore(IReadOnlyList<DetectedFace> faces, int frameHeight)
    {
        var best = 0.0;
        foreach (var f in faces)
        {
            var best1 = f.Confidence * Frontality(f) * SizeFactor(f.Height / Math.Max(1, frameHeight));
            best = Math.Max(best, best1);
        }
        return Math.Clamp(best, 0, 1);
    }

    /// <summary>
    /// 1 for a face looking roughly into the camera, 0 for a profile. In a profile the eyes collapse (eye distance
    /// below ~18 % of the face width) and the nose leaves the span between the eyes (offset above one eye distance).
    /// </summary>
    internal static double Frontality(DetectedFace f)
    {
        var (rx, lx, nx) = (f.Landmarks[0], f.Landmarks[2], f.Landmarks[4]);
        var eyeDistance = Math.Abs(lx - rx);
        if (eyeDistance < 1 || f.Width < 1) return 0;
        var eyeSpread = eyeDistance / f.Width;
        var noseOffset = Math.Abs(nx - (rx + lx) / 2) / eyeDistance;
        return Ramp(eyeSpread, 0.18, 0.28) * Ramp(1.2 - noseOffset, 0, 0.5);
    }

    private static double SizeFactor(double relativeHeight) => 0.2 + 0.8 * Ramp(relativeHeight, 0.03, 0.12);

    private static double Ramp(double x, double from, double to) => Math.Clamp((x - from) / (to - from), 0, 1);

    public void Dispose() => _session.Dispose();
}
