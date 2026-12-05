using System.Numerics;
using Valve.VR;
using VTR.Config;

namespace VTR.Services;

/// <summary>
/// OpenVR 右手坐标系（+X 右、+Y 上、-Z 前、+Z 面向观察者）的 3D 变换与防抖缓动数学。
/// HmdMatrix34_t 采用列向量布局：列0=Right、列1=Up、列2=+Z(Back/Normal)、列3=Position。
/// </summary>
public static class VrOverlayMath
{
    public const float Deg2Rad = MathF.PI / 180f;
    public const float Rad2Deg = 180f / MathF.PI;

    public static Vector3 GetPosition(in HmdMatrix34_t m) => new(m.m3, m.m7, m.m11);

    public static Vector3 GetRight(in HmdMatrix34_t m) => Vector3.Normalize(new Vector3(m.m0, m.m4, m.m8));

    public static Vector3 GetUp(in HmdMatrix34_t m) => Vector3.Normalize(new Vector3(m.m1, m.m5, m.m9));

    /// <summary>设备局部 +Z 轴（对 HMD 而言是后向；对 Overlay 而言是正面法线）。</summary>
    public static Vector3 GetBack(in HmdMatrix34_t m) => Vector3.Normalize(new Vector3(m.m2, m.m6, m.m10));

    /// <summary>设备局部 -Z 轴（对 HMD 与手柄而言是前向）。</summary>
    public static Vector3 GetForward(in HmdMatrix34_t m) => -GetBack(m);

    /// <summary>由右手正交基 (right, up, back) 与位置构造 OpenVR HmdMatrix34_t。</summary>
    public static HmdMatrix34_t FromBasis(Vector3 right, Vector3 up, Vector3 back, Vector3 pos) => new()
    {
        m0 = right.X, m1 = up.X, m2 = back.X, m3 = pos.X,
        m4 = right.Y, m5 = up.Y, m6 = back.Y, m7 = pos.Y,
        m8 = right.Z, m9 = up.Z, m10 = back.Z, m11 = pos.Z,
    };

    /// <summary>由右手正交基 (right, up, back) 构造单位四元数（System.Numerics 兼容）。</summary>
    public static Quaternion QuaternionFromBasis(Vector3 right, Vector3 up, Vector3 back)
    {
        // System.Numerics.Matrix4x4 为行向量矩阵：行0=Right，行1=Up，行2=Back(+Z)。
        var m = new Matrix4x4(
            right.X, right.Y, right.Z, 0f,
            up.X, up.Y, up.Z, 0f,
            back.X, back.Y, back.Z, 0f,
            0f, 0f, 0f, 1f);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }

    public static HmdMatrix34_t FromPose(Vector3 pos, Quaternion rot)
    {
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rot));
        var right = new Vector3(m.M11, m.M12, m.M13);
        var up = new Vector3(m.M21, m.M22, m.M23);
        var back = new Vector3(m.M31, m.M32, m.M33);
        return FromBasis(right, up, back, pos);
    }

    /// <summary>局部偏移与欧拉角（度）构造相对变换矩阵（用于 SetOverlayTransformTrackedDeviceRelative）。</summary>
    public static HmdMatrix34_t FromLocalOffsetEuler(Vector3 offset, float pitchDeg, float yawDeg, float rollDeg)
    {
        var rot = Quaternion.CreateFromYawPitchRoll(yawDeg * Deg2Rad, pitchDeg * Deg2Rad, rollDeg * Deg2Rad);
        return FromPose(offset, rot);
    }

    /// <summary>
    /// 从 OpenVR HmdMatrix34_t（列向量旋转矩阵 R_y(yaw) * R_x(pitch) * R_z(roll)）提取欧拉角（度）。
    /// 与 FromLocalOffsetEuler 精确互逆。
    /// </summary>
    public static (float PitchDeg, float YawDeg, float RollDeg) ExtractEulerDeg(in HmdMatrix34_t m)
    {
        float sinP = Math.Clamp(-m.m6, -1f, 1f);
        float pitch = MathF.Asin(sinP);
        float cosP = MathF.Cos(pitch);
        float yaw, roll;
        if (MathF.Abs(cosP) > 1e-4f)
        {
            yaw = MathF.Atan2(m.m2, m.m10);
            roll = MathF.Atan2(m.m4, m.m5);
        }
        else
        {
            roll = 0f;
            yaw = MathF.Atan2(-m.m8, m.m0);
        }
        return (pitch * Rad2Deg, yaw * Rad2Deg, roll * Rad2Deg);
    }

    /// <summary>用旋转矩阵的转置（即逆旋转）将世界方向向量转换到手柄局部坐标系。</summary>
    public static Vector3 WorldDirToLocal(in HmdMatrix34_t parentPose, Vector3 worldDir) => new(
        parentPose.m0 * worldDir.X + parentPose.m4 * worldDir.Y + parentPose.m8 * worldDir.Z,
        parentPose.m1 * worldDir.X + parentPose.m5 * worldDir.Y + parentPose.m9 * worldDir.Z,
        parentPose.m2 * worldDir.X + parentPose.m6 * worldDir.Y + parentPose.m10 * worldDir.Z);

    /// <summary>
    /// 根据玩家当前自然「看手表」姿势下的 HMD 与手柄世界位姿，
    /// 反算出让手背面板正面 (+Z) 精确对准眼睛且文字正向直立所需的局部欧拉角 (rot_pitch_deg, rot_yaw_deg, rot_roll_deg)。
    /// </summary>
    public static (float PitchDeg, float YawDeg, float RollDeg) ComputeRecommendedWristEuler(
        in HmdMatrix34_t hmdPose,
        in HmdMatrix34_t controllerPose,
        VrOverlayConfig.WristOverlaySettings cfg)
    {
        var currentLocal = ComputeWristLocalTransform(cfg);
        var currentWorld = Multiply(controllerPose, currentLocal);
        Vector3 panelPos = GetPosition(currentWorld);
        Vector3 hmdPos = GetPosition(hmdPose);
        Vector3 hmdUp = GetUp(hmdPose);

        Vector3 toHmd = hmdPos - panelPos;
        Vector3 worldZ = toHmd.LengthSquared() > 1e-6f ? Vector3.Normalize(toHmd) : -GetForward(hmdPose);
        Vector3 xCross = Vector3.Cross(hmdUp, worldZ);
        Vector3 worldX = xCross.LengthSquared() > 1e-6f ? Vector3.Normalize(xCross) : GetRight(hmdPose);
        Vector3 worldY = Vector3.Normalize(Vector3.Cross(worldZ, worldX));

        // 转入手柄局部坐标系
        Vector3 localX = Vector3.Normalize(WorldDirToLocal(controllerPose, worldX));
        Vector3 localY = Vector3.Normalize(WorldDirToLocal(controllerPose, worldY));
        Vector3 localZ = Vector3.Normalize(WorldDirToLocal(controllerPose, worldZ));

        var localMat = FromBasis(localX, localY, localZ, Vector3.Zero);

        // 若挂载面为 inner，ComputeWristLocalTransform 会前置一次 R_z(180°)，这里乘以逆变换（同为 R_z(180°)）还原出配置应填角度
        if (cfg.MountSide == "inner")
        {
            var flipZ = new HmdMatrix34_t { m0 = -1f, m5 = -1f, m10 = 1f };
            localMat = Multiply(flipZ, localMat);
        }

        return ExtractEulerDeg(localMat);
    }

    /// <summary>3×4 仿射矩阵相乘：result = a * b（列向量约定，b 在局部、a 为父级世界矩阵）。</summary>
    public static HmdMatrix34_t Multiply(in HmdMatrix34_t a, in HmdMatrix34_t b) => new()
    {
        m0 = a.m0 * b.m0 + a.m1 * b.m4 + a.m2 * b.m8,
        m1 = a.m0 * b.m1 + a.m1 * b.m5 + a.m2 * b.m9,
        m2 = a.m0 * b.m2 + a.m1 * b.m6 + a.m2 * b.m10,
        m3 = a.m0 * b.m3 + a.m1 * b.m7 + a.m2 * b.m11 + a.m3,

        m4 = a.m4 * b.m0 + a.m5 * b.m4 + a.m6 * b.m8,
        m5 = a.m4 * b.m1 + a.m5 * b.m5 + a.m6 * b.m9,
        m6 = a.m4 * b.m2 + a.m5 * b.m6 + a.m6 * b.m10,
        m7 = a.m4 * b.m3 + a.m5 * b.m7 + a.m6 * b.m11 + a.m7,

        m8 = a.m8 * b.m0 + a.m9 * b.m4 + a.m10 * b.m8,
        m9 = a.m8 * b.m1 + a.m9 * b.m5 + a.m10 * b.m9,
        m10 = a.m8 * b.m2 + a.m9 * b.m6 + a.m10 * b.m10,
        m11 = a.m8 * b.m3 + a.m9 * b.m7 + a.m10 * b.m11 + a.m11,
    };

    /// <summary>
    /// 构造手背/手腕内侧相对手柄的局部变换矩阵。
    /// "back" 直接使用配置的偏移与欧拉角；"inner" 绕手柄前臂 Z 轴翻转 180°，
    /// 将手背朝向与位置自动映射到掌心/手腕内侧，同时保持翻转掌心看表时文字正向可读。
    /// </summary>
    public static HmdMatrix34_t ComputeWristLocalTransform(VrOverlayConfig.WristOverlaySettings cfg)
    {
        var baseLocal = FromLocalOffsetEuler(
            new Vector3(cfg.OffsetXM, cfg.OffsetYM, cfg.OffsetZM),
            cfg.RotPitchDeg,
            cfg.RotYawDeg,
            cfg.RotRollDeg);

        if (cfg.MountSide != "inner") return baseLocal;

        // 绕 Z 轴旋转 180°：X -> -X, Y -> -Y, Z -> +Z
        var flipZ = new HmdMatrix34_t
        {
            m0 = -1f, m5 = -1f, m10 = 1f,
        };
        return Multiply(flipZ, baseLocal);
    }

    /// <summary>
    /// 翻手显隐判定（带距离保险）：
    /// 1) 面板与头显距离超过 MaxDistanceM 时强制淡出隐藏（防止手放在腿上时因手背朝上误显示）；
    /// 2) 计算手背面板世界法线 (+Z) 与「面板指向头显」单位向量的夹角（< ShowAngleDeg 显示，> HideAngleDeg 隐藏）；
    /// 3) 校验头显视线 (-HmdZ) 与「头显指向面板」的夹角（超出 HmdGazeMaxDeg 淡出，防止余光外误触发）。
    /// 返回平滑后的目标显隐因子 [0..1]、法线夹角、注视角与面板距头显距离。
    /// </summary>
    public static (float VisibilityFactor, float PanelAngleDeg, float GazeAngleDeg, float DistanceM) EvaluateWristVisibility(
        in HmdMatrix34_t hmdPose,
        in HmdMatrix34_t controllerPose,
        in HmdMatrix34_t wristLocal,
        VrOverlayConfig.WristOverlaySettings cfg)
    {
        var wristWorld = Multiply(controllerPose, wristLocal);
        Vector3 panelPos = GetPosition(wristWorld);
        Vector3 panelNormal = GetBack(wristWorld);
        Vector3 hmdPos = GetPosition(hmdPose);
        Vector3 hmdForward = GetForward(hmdPose);

        Vector3 toHmdVec = hmdPos - panelPos;
        float distSq = toHmdVec.LengthSquared();
        if (distSq < 1e-6f) return (0f, 180f, 180f, 0f);

        float dist = MathF.Sqrt(distSq);
        Vector3 toHmd = toHmdVec / dist;

        // 面板正面法线与指向头显方向的点积
        float dotPanel = Math.Clamp(Vector3.Dot(panelNormal, toHmd), -1f, 1f);
        float panelAngleDeg = MathF.Acos(dotPanel) * Rad2Deg;

        // 头显前向与指向面板方向 (-toHmd) 的点积
        float dotGaze = Math.Clamp(Vector3.Dot(hmdForward, -toHmd), -1f, 1f);
        float gazeAngleDeg = MathF.Acos(dotGaze) * Rad2Deg;

        // 距离保险：仅当手确实抬到眼前（<= MaxDistanceM）才显示，留 8cm 平滑过渡区
        float distSoftStart = MathF.Max(0.24f, cfg.MaxDistanceM - 0.08f);
        float distFactor;
        if (dist <= distSoftStart)
            distFactor = 1f;
        else if (dist >= cfg.MaxDistanceM)
            distFactor = 0f;
        else
            distFactor = (cfg.MaxDistanceM - dist) / MathF.Max(0.02f, cfg.MaxDistanceM - distSoftStart);

        float panelFactor;
        if (panelAngleDeg <= cfg.ShowAngleDeg)
            panelFactor = 1f;
        else if (panelAngleDeg >= cfg.HideAngleDeg)
            panelFactor = 0f;
        else
            panelFactor = (cfg.HideAngleDeg - panelAngleDeg) / MathF.Max(1f, cfg.HideAngleDeg - cfg.ShowAngleDeg);

        float gazeSoftStart = MathF.Max(10f, cfg.HmdGazeMaxDeg - 12f);
        float gazeFactor;
        if (gazeAngleDeg <= gazeSoftStart)
            gazeFactor = 1f;
        else if (gazeAngleDeg >= cfg.HmdGazeMaxDeg)
            gazeFactor = 0f;
        else
            gazeFactor = (cfg.HmdGazeMaxDeg - gazeAngleDeg) / MathF.Max(1f, cfg.HmdGazeMaxDeg - gazeSoftStart);

        return (Math.Clamp(panelFactor * gazeFactor * distFactor, 0f, 1f), panelAngleDeg, gazeAngleDeg, dist);
    }

    /// <summary>将局部方向向量转换到世界坐标系（忽略平移）。</summary>
    public static Vector3 LocalDirToWorld(in HmdMatrix34_t pose, Vector3 localDir) => new(
        pose.m0 * localDir.X + pose.m1 * localDir.Y + pose.m2 * localDir.Z,
        pose.m4 * localDir.X + pose.m5 * localDir.Y + pose.m6 * localDir.Z,
        pose.m8 * localDir.X + pose.m9 * localDir.Y + pose.m10 * localDir.Z);

    /// <summary>将局部点转换到世界坐标系（含平移）。</summary>
    public static Vector3 LocalPointToWorld(in HmdMatrix34_t pose, Vector3 localPoint) => new(
        pose.m0 * localPoint.X + pose.m1 * localPoint.Y + pose.m2 * localPoint.Z + pose.m3,
        pose.m4 * localPoint.X + pose.m5 * localPoint.Y + pose.m6 * localPoint.Z + pose.m7,
        pose.m8 * localPoint.X + pose.m9 * localPoint.Y + pose.m10 * localPoint.Z + pose.m11);

    /// <summary>
    /// 计算校准后的射线起点与世界方向（叠加局部偏移 + RayPitchDeg/RayYawDeg）。
    /// </summary>
    public static (Vector3 Origin, Vector3 Direction) ComputeCalibratedRay(
        in HmdMatrix34_t rayControllerPose,
        VrOverlayConfig.WristOverlaySettings cfg)
    {
        Vector3 localOrigin = new(cfg.RayOffsetXM, cfg.RayOffsetYM, cfg.RayOffsetZM);
        Vector3 worldOrigin = LocalPointToWorld(rayControllerPose, localOrigin);

        var rot = Quaternion.CreateFromYawPitchRoll(cfg.RayYawDeg * Deg2Rad, cfg.RayPitchDeg * Deg2Rad, 0f);
        Vector3 localDir = Vector3.Transform(new Vector3(0f, 0f, -1f), rot);
        Vector3 worldDir = Vector3.Normalize(LocalDirToWorld(rayControllerPose, localDir));
        return (worldOrigin, worldDir);
    }

    /// <summary>
    /// 激光一键校准：根据当前射线手柄位姿与手背面板中心点，
    /// 反算出让激光精确指向面板中央所需的 (ray_pitch_deg, ray_yaw_deg)。
    /// </summary>
    public static (float PitchDeg, float YawDeg) ComputeRecommendedRayAngles(
        in HmdMatrix34_t rayControllerPose,
        in HmdMatrix34_t wristControllerPose,
        in HmdMatrix34_t wristLocalTransform,
        VrOverlayConfig.WristOverlaySettings cfg)
    {
        var wristWorld = Multiply(wristControllerPose, wristLocalTransform);
        Vector3 panelCenter = GetPosition(wristWorld);
        Vector3 rayOrigin = LocalPointToWorld(rayControllerPose, new Vector3(cfg.RayOffsetXM, cfg.RayOffsetYM, cfg.RayOffsetZM));

        Vector3 toPanel = panelCenter - rayOrigin;
        if (toPanel.LengthSquared() < 1e-6f) return (cfg.RayPitchDeg, cfg.RayYawDeg);
        Vector3 desiredWorldDir = Vector3.Normalize(toPanel);
        Vector3 localDir = Vector3.Normalize(WorldDirToLocal(rayControllerPose, desiredWorldDir));

        // 逆解 q_y(yaw) * q_x(pitch) * (0, 0, -1) = (-sin(y)*cos(p), sin(p), -cos(y)*cos(p))
        float pitchRad = MathF.Asin(Math.Clamp(localDir.Y, -1f, 1f));
        float yawRad = MathF.Atan2(-localDir.X, -localDir.Z);
        return (pitchRad * Rad2Deg, yawRad * Rad2Deg);
    }

    /// <summary>
    /// 构造绕激光轴朝向头显的广告牌 3D 光束矩阵（局部 +Y 沿光束方向，+Z 朝向眼睛），
    /// 保证无论从哪个视角看激光都保持完整宽度而不出现侧面变薄消失。
    /// </summary>
    public static HmdMatrix34_t ComputeLaserBeamTransform(Vector3 start, Vector3 end, Vector3 hmdPos)
    {
        Vector3 delta = end - start;
        float len = delta.Length();
        Vector3 yAxis = len > 1e-5f ? delta / len : new Vector3(0f, 1f, 0f);
        Vector3 mid = (start + end) * 0.5f;

        Vector3 toEye = hmdPos - mid;
        Vector3 viewDir = toEye.LengthSquared() > 1e-6f ? Vector3.Normalize(toEye) : new Vector3(0f, 0f, 1f);

        Vector3 xCross = Vector3.Cross(yAxis, viewDir);
        if (xCross.LengthSquared() < 1e-6f)
            xCross = Vector3.Cross(yAxis, MathF.Abs(yAxis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        Vector3 xAxis = Vector3.Normalize(xCross);
        Vector3 zAxis = Vector3.Normalize(Vector3.Cross(xAxis, yAxis));

        return FromBasis(xAxis, yAxis, zAxis, mid);
    }

    /// <summary>构造紧贴手背面板正面（略前移 2.5mm）的独立激光落点光斑矩阵。</summary>
    public static HmdMatrix34_t ComputeLaserDotTransform(
        in HmdMatrix34_t wristControllerPose,
        in HmdMatrix34_t wristLocalTransform,
        Vector3 hitWorldPoint)
    {
        var wristWorld = Multiply(wristControllerPose, wristLocalTransform);
        Vector3 right = GetRight(wristWorld);
        Vector3 up = GetUp(wristWorld);
        Vector3 normal = GetBack(wristWorld);
        return FromBasis(right, up, normal, hitWorldPoint + normal * 0.0025f);
    }

    /// <summary>
    /// 手背平面覆层的精确解析射线求交（严格使用纹理真实宽高比 texHeight/texWidth，仅响应正面命中）：
    /// 规避 OpenVR ComputeOverlayIntersection 在 D3D11 SetOverlayTexture 下按 1:1 正方形估算高度导致的
    /// 上下空白区域误命中及纵向光标偏移问题，并省去一次跨进程 IPC。
    /// </summary>
    public static bool IntersectFlatOverlayQuad(
        in HmdMatrix34_t wristControllerPose,
        in HmdMatrix34_t wristLocalTransform,
        float widthM,
        int texWidth,
        int texHeight,
        bool flipVertical,
        Vector3 rayOrigin,
        Vector3 rayDir,
        float maxDistanceM,
        out Vector3 hitWorldPoint,
        out float distanceM,
        out float u,
        out float vTopOrigin)
    {
        hitWorldPoint = Vector3.Zero;
        distanceM = float.NaN;
        u = 0f;
        vTopOrigin = 0f;

        if (widthM <= 1e-4f || texWidth <= 0 || texHeight <= 0) return false;

        var wristWorld = Multiply(wristControllerPose, wristLocalTransform);
        Vector3 center = GetPosition(wristWorld);
        Vector3 right = GetRight(wristWorld);
        Vector3 up = GetUp(wristWorld);
        Vector3 normal = GetBack(wristWorld);

        // 只允许射线从正面 (+Z 法线一侧) 射入，背面不触发
        float denom = Vector3.Dot(rayDir, normal);
        if (denom >= -1e-4f) return false;

        float t = Vector3.Dot(center - rayOrigin, normal) / denom;
        // 允许极近距离贴近甚至轻微穿透面板平面（最多 -6cm）仍保持命中，避免手柄靠近手背面板时操作中断
        if (!float.IsFinite(t) || t < -0.06f || t > maxDistanceM) return false;

        Vector3 hit = rayOrigin + rayDir * t;
        Vector3 offset = hit - center;
        float localX = Vector3.Dot(offset, right);
        float localY = Vector3.Dot(offset, up);

        float heightM = widthM * (texHeight / (float)texWidth);
        float halfW = widthM * 0.5f;
        float halfH = heightM * 0.5f;

        if (MathF.Abs(localX) > halfW || MathF.Abs(localY) > halfH) return false;

        hitWorldPoint = hit;
        distanceM = t;
        u = Math.Clamp(localX / widthM + 0.5f, 0f, 1f);
        float vBottom = Math.Clamp(localY / heightM + 0.5f, 0f, 1f);
        vTopOrigin = flipVertical ? vBottom : 1f - vBottom;
        return true;
    }

    /// <summary>计算两个四元数之间的最小夹角（度）。</summary>
    public static float AngleDegrees(Quaternion a, Quaternion b)
    {
        float dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)));
        dot = Math.Clamp(dot, 0f, 1f);
        return 2f * MathF.Acos(dot) * Rad2Deg;
    }

    /// <summary>
    /// 计算头显战术 HUD 的目标世界位姿：
    /// 位于头显前方 DistanceM、略偏离中心准星 (OffsetXM, OffsetYM)，正面 (+Z) 朝向头显，
    /// 并叠加可选的局部欧拉角微调。
    /// </summary>
    public static (Vector3 Pos, Quaternion Rot) ComputeHudTarget(in HmdMatrix34_t hmdPose, VrOverlayConfig.HudOverlaySettings cfg)
    {
        Vector3 hmdPos = GetPosition(hmdPose);
        Vector3 hmdRight = GetRight(hmdPose);
        Vector3 hmdUp = GetUp(hmdPose);
        Vector3 hmdForward = GetForward(hmdPose);

        Vector3 targetPos = hmdPos
            + hmdRight * cfg.OffsetXM
            + hmdUp * cfg.OffsetYM
            + hmdForward * cfg.DistanceM;

        // 面板正面法线 (+Z) 指向头显眼睛，保证最佳可读性与目镜微弧面包围感。
        Vector3 toHmd = hmdPos - targetPos;
        Vector3 zAxis = toHmd.LengthSquared() > 1e-6f ? Vector3.Normalize(toHmd) : -hmdForward;

        // 右手正交基：Cross(Up, +Z) = +X (Right)，Cross(+Z, +X) = +Y (Up)。
        Vector3 xCross = Vector3.Cross(hmdUp, zAxis);
        Vector3 xAxis = xCross.LengthSquared() > 1e-6f ? Vector3.Normalize(xCross) : hmdRight;
        Vector3 yAxis = Vector3.Normalize(Vector3.Cross(zAxis, xAxis));

        Quaternion baseRot = QuaternionFromBasis(xAxis, yAxis, zAxis);
        if (MathF.Abs(cfg.RotPitchDeg) > 1e-3f || MathF.Abs(cfg.RotYawDeg) > 1e-3f || MathF.Abs(cfg.RotRollDeg) > 1e-3f)
        {
            var localEuler = Quaternion.CreateFromYawPitchRoll(
                cfg.RotYawDeg * Deg2Rad,
                cfg.RotPitchDeg * Deg2Rad,
                cfg.RotRollDeg * Deg2Rad);
            // System.Numerics 四元数乘积 qOuter * qInner 先施加 qInner（局部微调），再施加 qOuter（世界基）。
            baseRot = Quaternion.Normalize(baseRot * localEuler);
        }

        return (targetPos, baseRot);
    }

    /// <summary>沿覆层自身局部 +X 轴平移中心点（在激活态横向停靠头像时保持安全偏移，避免侵入中心准星）。</summary>
    public static HmdMatrix34_t OffsetAlongLocalX(in HmdMatrix34_t mat, float deltaX)
    {
        if (MathF.Abs(deltaX) < 1e-6f) return mat;
        var result = mat;
        result.m3 += mat.m0 * deltaX;
        result.m7 += mat.m4 * deltaX;
        result.m11 += mat.m8 * deltaX;
        return result;
    }

    /// <summary>沿覆层自身局部 +Y 轴平移中心点（在 HUD 纹理向下动态扩展时锁定顶边 3D 位置，避免上部被往上顶）。</summary>
    public static HmdMatrix34_t OffsetAlongLocalY(in HmdMatrix34_t mat, float deltaY)
    {
        if (MathF.Abs(deltaY) < 1e-6f) return mat;
        var result = mat;
        result.m3 += mat.m1 * deltaY;
        result.m7 += mat.m5 * deltaY;
        result.m11 += mat.m9 * deltaY;
        return result;
    }

    /// <summary>
    /// 基于与主 HUD 完全相同的头显基准位姿，计算视野中下方安全区 COD 滚动字幕的目标世界位姿。
    /// </summary>
    public static (Vector3 Pos, Quaternion Rot) ComputeSubtitleTarget(in HmdMatrix34_t hmdPose, VrOverlayConfig.HudOverlaySettings cfg)
    {
        Vector3 hmdPos = GetPosition(hmdPose);
        Vector3 hmdRight = GetRight(hmdPose);
        Vector3 hmdUp = GetUp(hmdPose);
        Vector3 hmdForward = GetForward(hmdPose);

        Vector3 targetPos = hmdPos
            + hmdUp * cfg.SubtitleOffsetYM
            + hmdForward * cfg.DistanceM;

        Vector3 toHmd = hmdPos - targetPos;
        Vector3 zAxis = toHmd.LengthSquared() > 1e-6f ? Vector3.Normalize(toHmd) : -hmdForward;
        Vector3 xCross = Vector3.Cross(hmdUp, zAxis);
        Vector3 xAxis = xCross.LengthSquared() > 1e-6f ? Vector3.Normalize(xCross) : hmdRight;
        Vector3 yAxis = Vector3.Normalize(Vector3.Cross(zAxis, xAxis));

        return (targetPos, QuaternionFromBasis(xAxis, yAxis, zAxis));
    }

    /// <summary>帧率无关指数平滑系数：1 - exp(-lambda * dt)。</summary>
    public static float ExpLerpFactor(float damping, float dtSeconds)
    {
        if (dtSeconds <= 0f) return 0f;
        return 1f - MathF.Exp(-Math.Max(0.1f, damping) * dtSeconds);
    }
}

/// <summary>
/// 头显 HUD 空间防抖滤波器：
/// 结合“微小角度/位移死区（消除头部微颤）”与“高响应指数 Lerp/Slerp 阻尼插值”，
/// 并在面板由隐藏转为显示时立即吸附到当前视线前方，避免跨房间飞入。
/// </summary>
public sealed class HudPoseSmoother
{
    private bool _initialized;
    private Vector3 _anchorHmdPos;
    private Quaternion _anchorHmdRot = Quaternion.Identity;
    private Vector3 _smoothedHmdPos;
    private Quaternion _smoothedHmdRot = Quaternion.Identity;

    public void Reset() => _initialized = false;

    private HmdMatrix34_t UpdateSmoothedHmd(in HmdMatrix34_t hmdPose, VrOverlayConfig.HudOverlaySettings cfg, float dtSeconds, bool snapNow)
    {
        Vector3 targetPos = VrOverlayMath.GetPosition(hmdPose);
        Quaternion targetRot = VrOverlayMath.QuaternionFromBasis(
            VrOverlayMath.GetRight(hmdPose),
            VrOverlayMath.GetUp(hmdPose),
            VrOverlayMath.GetBack(hmdPose));

        if (!_initialized || snapNow)
        {
            _anchorHmdPos = _smoothedHmdPos = targetPos;
            _anchorHmdRot = _smoothedHmdRot = targetRot;
            _initialized = true;
            return VrOverlayMath.FromPose(_smoothedHmdPos, _smoothedHmdRot);
        }

        // 角度与位移死区：头部轻微颤动不推动目镜基准锚点，超出死区后平滑追随。
        float angleDiff = VrOverlayMath.AngleDegrees(_anchorHmdRot, targetRot);
        float posDiff = Vector3.Distance(_anchorHmdPos, targetPos);

        if (angleDiff > cfg.AngleDeadzoneDeg)
        {
            float excess = (angleDiff - cfg.AngleDeadzoneDeg) / angleDiff;
            _anchorHmdRot = Quaternion.Slerp(_anchorHmdRot, targetRot, excess);
        }

        if (posDiff > cfg.PosDeadzoneM)
        {
            float excess = (posDiff - cfg.PosDeadzoneM) / posDiff;
            _anchorHmdPos = Vector3.Lerp(_anchorHmdPos, targetPos, excess);
        }

        float tPos = VrOverlayMath.ExpLerpFactor(cfg.PosDamping, dtSeconds);
        float tRot = VrOverlayMath.ExpLerpFactor(cfg.RotDamping, dtSeconds);

        _smoothedHmdPos = Vector3.Lerp(_smoothedHmdPos, _anchorHmdPos, tPos);
        _smoothedHmdRot = Quaternion.Slerp(_smoothedHmdRot, _anchorHmdRot, tRot);

        return VrOverlayMath.FromPose(_smoothedHmdPos, _smoothedHmdRot);
    }

    public HmdMatrix34_t Update(in HmdMatrix34_t hmdPose, VrOverlayConfig.HudOverlaySettings cfg, float dtSeconds, bool snapNow)
    {
        var smoothedHmd = UpdateSmoothedHmd(hmdPose, cfg, dtSeconds, snapNow);
        var (pos, rot) = VrOverlayMath.ComputeHudTarget(smoothedHmd, cfg);
        return VrOverlayMath.FromPose(pos, rot);
    }

    /// <summary>同步产出共用同一套缓动防抖基准的「左上角主 HUD」与「中下方滚动字幕」世界矩阵。</summary>
    public (HmdMatrix34_t Comms, HmdMatrix34_t Subtitles) UpdateVisor(
        in HmdMatrix34_t hmdPose,
        VrOverlayConfig.HudOverlaySettings cfg,
        float dtSeconds,
        bool snapNow)
    {
        var smoothedHmd = UpdateSmoothedHmd(hmdPose, cfg, dtSeconds, snapNow);
        var (hudPos, hudRot) = VrOverlayMath.ComputeHudTarget(smoothedHmd, cfg);
        var (subPos, subRot) = VrOverlayMath.ComputeSubtitleTarget(smoothedHmd, cfg);
        return (VrOverlayMath.FromPose(hudPos, hudRot), VrOverlayMath.FromPose(subPos, subRot));
    }
}
