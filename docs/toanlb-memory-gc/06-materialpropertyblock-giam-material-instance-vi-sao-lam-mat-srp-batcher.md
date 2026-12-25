---
title: "MaterialPropertyBlock giúp tránh nhân bản Material, nhưng vì sao lại làm mất SRP Batcher trên URP?"
url: https://toanlb.dev/posts/materialpropertyblock-giam-material-instance-vi-sao-lam-mat-srp-batcher/
date: 2026-11-25
reading_time: "~17 phút đọc"
tags: [rendering-shader, memory-garbage-collection]
---

# MaterialPropertyBlock giúp tránh nhân bản Material, nhưng vì sao lại làm mất SRP Batcher trên URP?

> Nguồn: https://toanlb.dev/posts/materialpropertyblock-giam-material-instance-vi-sao-lam-mat-srp-batcher/  
> Ngày đăng: 25 Nov, 2026 • ~17 phút đọc

Trong quá trình phát triển game Unity ở quy mô thương mại, nhu cầu thay đổi thuộc tính hiển thị riêng lẻ cho từng đối tượng tại runtime xuất hiện ở hầu hết mọi phân hệ: làm nổi bật vật phẩm khi người chơi trỏ vào, đổi tông màu trang bị theo cấp độ, kích hoạt hiệu ứng trạng thái trên nhân vật, hoặc điều chỉnh độ mờ và mức độ tan biến của các khối môi trường tương tác.

Ở giai đoạn sử dụng Built-in Render Pipeline, một bài học kinh điển mà nhiều anh em dev đã trải qua là tránh đụng trực tiếp vào `renderer.material`. Sau khi va chạm với [bẫy Copy-on-Access của Renderer.material](https://toanlb.dev/posts/renderer-material-vs-renderer-sharedmaterial-materialpropertyblock/) gây nhân bản hàng loạt `Material (Instance)` và rò rỉ bộ nhớ C++ Native, giải pháp quen thuộc được áp dụng rộng rãi là chuyển sang `MaterialPropertyBlock`. Trên Built-in pipeline, cách làm này giữ bộ nhớ ổn định, không sinh thêm bản sao Material và phối hợp nhịp nhàng với GPU Instancing.

Tuy nhiên, khi dự án nâng cấp lên Universal Render Pipeline (URP) và bật SRP Batcher để tối ưu hiệu năng CPU, một nghịch lý thường xảy ra. Những nhóm đối tượng đang chạy `MaterialPropertyBlock` ổn định trước đây bỗng nhiên bị tách hoàn toàn khỏi SRP Batch. Khi mở Frame Debugger lên kiểm tra, từng lệnh vẽ đứng trơ trọi với lý do `MaterialPropertyBlock is used`, còn [chi phí SetPass Call trên CPU Render Thread](https://toanlb.dev/posts/draw-call-nhieu-co-dong-nghia-game-cham-diem-nghen-gpu/) bắt đầu tăng lên rõ rệt.

Tại sao một công cụ sinh ra để bảo vệ bộ nhớ và tối ưu batching lại xung đột trực diện với kiến trúc của SRP Batcher? Và trên URP hoặc Unity 6.3 trở lên (`6000.3`), chúng ta có những hướng đi nào để tùy biến từng đối tượng mà không đánh mất hiệu năng của SRP Batcher?

---

## 1. Bản chất dưới tầng phần cứng: Vì sao MaterialPropertyBlock xung đột với SRP Batcher?

Để nhìn thấy gốc rễ của xung đột này, cần đặt cơ chế lưu trữ dữ liệu của `MaterialPropertyBlock` cạnh [cơ chế CBUFFER của SRP Batcher](https://toanlb.dev/posts/static-batching-gpu-instancing-srp-batcher-ban-chat-va-trade-off/) dưới tầng GPU VRAM.

### Vai trò thực sự của MaterialPropertyBlock

Về bản chất, `MaterialPropertyBlock` không tạo ra một tài nguyên Material mới. Ở tầng C++ của Unity Engine, nó là một bảng dữ liệu key-value gọn nhẹ được gắn trực tiếp lên component `Renderer`. Hàng trăm đối tượng vẫn trỏ chung về một `sharedMaterial` gốc duy nhất. Trước khi GPU vẽ đối tượng nào, CPU trích xuất các giá trị ghi đè từ bảng key-value của `Renderer` đó để nạp đè tạm thời vào bộ đệm uniform trước lệnh vẽ.

Cơ chế này giải quyết trọn vẹn bài toán của Built-in Render Pipeline: không tốn RAM nhân bản Material, không để lại tài nguyên mồ côi trên C++ Native Heap khi gọi `Destroy(gameObject)`, và đóng gói được vào mảng uniform của GPU Instancing.

### Kiến trúc CBUFFER tách đôi của SRP Batcher

Khi chuyển sang URP hoặc HDRP, SRP Batcher tiếp cận bài toán tối ưu CPU theo một triết lý hoàn toàn khác. Thay vì gộp các Mesh lại hay ép dữ liệu vào từng lệnh vẽ, SRP Batcher giữ nguyên các bộ đệm hằng số (Constant Buffer - CBUFFER) thường trực ngay trên GPU VRAM và chia thành hai vùng trách nhiệm rành mạch:

1. **Khối `UnityPerMaterial`:** Lưu trữ toàn bộ thuộc tính tĩnh ở cấp độ Material như `_BaseColor`, `_Smoothness`, `_Metallic`, hay thông số Tiling/Offset. Vùng nhớ này được đẩy sẵn lên VRAM và giữ nguyên vị trí. Chừng nào thông số trên asset `.mat` không bị sửa, CPU Render Thread không cần đóng gói và upload lại dữ liệu Material ở mỗi frame, mà chỉ cần trỏ lại offset bộ nhớ đã nằm sẵn trên GPU.
2. **Khối `UnityPerDraw`:** Lưu trữ dữ liệu biến thiên theo từng thực thể `Renderer`, bao gồm ma trận biến đổi không gian `unity_ObjectToWorld`, `unity_WorldToObject`, hệ số Lightmap và Light Probe.

```mermaid
flowchart LR
    subgraph SG_SRP["Luồng chuẩn SRP Batcher (URP/HDRP)"]
        direction TB
        M1["Shared Material<br/>Ghi cố định vào CBUFFER UnityPerMaterial"]
        D1["Từng Renderer<br/>Chỉ cập nhật khối UnityPerDraw"]
        R1["CPU chỉ đổi con trỏ offset VRAM<br/>Batch nhanh ở tốc độ micro-giây"]
        M1 --> R1
        D1 --> R1
    end
    subgraph SG_MPB["Luồng bị ngắt khi gắn MaterialPropertyBlock"]
        direction TB
        M2["Gắn MaterialPropertyBlock<br/>Ghi đè _BaseColor theo từng Renderer"]
        D2["Phá vỡ layout tĩnh UnityPerMaterial<br/>Không thể dùng con trỏ offset VRAM"]
        R2["Hạ cấp về Non-SRP Fallback<br/>CPU tự nạp lại state mỗi lệnh vẽ"]
        M2 --> D2
        D2 --> R2
    end
    R1 -.->|"Gọi Renderer.SetPropertyBlock"| M2
```

### Điểm đứt gãy khi dùng chung

Trong mọi Shader viết theo chuẩn tương thích SRP Batcher (như `Universal Render Pipeline/Lit`), các biến tùy biến bề mặt như `_BaseColor` bắt buộc phải khai báo nằm gọn bên trong khối `CBUFFER_START(UnityPerMaterial)`.

Khi gắn `MaterialPropertyBlock` lên một `Renderer` để ghi đè `_BaseColor`, đoạn code đang ép một biến vốn được định nghĩa là **tĩnh ở cấp độ Material (`UnityPerMaterial`)** phải biến thành **dữ liệu động ở cấp độ từng lệnh vẽ (`Per-Draw`)**.

Lúc này, vùng nhớ `UnityPerMaterial` dựng sẵn trên GPU VRAM không còn khớp với dữ liệu thực sự cần vẽ của đối tượng đó. CPU Render Thread không thể thực hiện thao tác đổi con trỏ offset tốc độ cao như thiết kế ban đầu nữa. Hệ quả là URP buộc phải loại đối tượng đó khỏi SRP Batch, hạ cấp nó xuống luồng render truyền thống (Non-SRP Batcher fallback). Ở luồng dự phòng này, CPU phải tự thu thập, sắp xếp và đẩy lại toàn bộ uniform state cho lệnh vẽ đó, làm đội chi phí chuẩn bị lệnh trên CPU.

### Cạm bẫy thầm lặng của `HasPropertyBlock()` và `Clear()`

Một chi tiết thực tế dễ gây nhầm lẫn khi debug trên URP là sự khác biệt giữa `MaterialPropertyBlock.Clear()` và `Renderer.SetPropertyBlock(null)`. Hàm `block.Clear()` chỉ xóa các cặp key-value bên trong instance `MaterialPropertyBlock` ở bộ nhớ (`block.isEmpty == true`), hoàn toàn không tự gỡ block đó ra khỏi component `Renderer` dưới tầng C++.

Nếu lập trình viên chỉ gọi `block.Clear()` để tái sử dụng biến `block` mà không tháo khỏi `Renderer` cũ, hàm `renderer.HasPropertyBlock()` vẫn trả về `true` và đối tượng đó tiếp tục bị loại khỏi SRP Batcher. Để gỡ hoàn toàn `MaterialPropertyBlock` và đưa `Renderer` quay lại luồng SRP Batcher, bắt buộc phải truyền thẳng `null` vào `SetPropertyBlock`:

```csharp
using UnityEngine;

public static class PropertyBlockCleanupUtility
{
    public static void DetachPropertyBlock(Renderer targetRenderer)
    {
        if (targetRenderer != null && targetRenderer.HasPropertyBlock())
        {
            // Gỡ hoàn toàn PropertyBlock khỏi C++ Renderer để khôi phục SRP Batcher
            targetRenderer.SetPropertyBlock(null);
        }
    }
}
```

---

## 2. Cây quyết định và các phương án thay thế trên URP

Khi làm việc với URP hoặc HDRP, không có một công cụ nào giải quyết tốt mọi trường hợp. Việc chọn cách tùy biến thông số hiển thị cho từng đối tượng phụ thuộc trực tiếp vào hai yếu tố: số lượng trạng thái biến thiên (hữu hạn hay liên tục mỗi frame) và loại component đang sử dụng (`MeshRenderer` hay `SkinnedMeshRenderer`).

```mermaid
flowchart TD
    Start["Cần tùy biến hiển thị từng đối tượng trên URP"] --> Q1{"Số lượng trạng thái có hữu hạn không?"}
    Q1 -->|"Hữu hạn (vài màu / trạng thái)"| A1["Hoán đổi SharedMaterial<br/>Giữ 100% SRP Batcher & Hỗ trợ Mesh có xương"]
    Q1 -->|"Biến thiên liên tục mỗi frame"| Q2{"Cùng Mesh & Không dùng SkinnedMesh?"}
    Q2 -->|"Đúng (Cỏ, đạn, prop lặp lại)"| A2["Chuyển sang GPU Instancing<br/>Bật Instancing & dùng UNITY_INSTANCING_BUFFER"]
    Q2 -->|"Khác Mesh hoặc có xương Animator"| Q3{"Dự án có dùng Unity 6.3+ (6000.3)?"}
    Q3 -->|"Có (Unity 6.3+)"| A3["Dùng SetShaderUserValue<br/>Đọc unity_RendererUserValue giữ SRP Batcher"]
    Q3 -->|"Bản Unity cũ hơn (gồm 6.0 LTS)"| A4["Đẩy vào Vertex Color / Kênh UV<br/>Hoặc chấp nhận nhóm nhỏ Non-SRP"]
```

Cần lưu ý một điều kiện rất quan trọng ở nhánh `GPU Instancing`: trong URP, SRP Batcher có độ ưu tiên cao hơn GPU Instancing (tích `Enable GPU Instancing` trên Material sẽ bị SRP Batcher bỏ qua khi không gắn MPB). Khi đã gắn `MaterialPropertyBlock`, đối tượng sẽ rời khỏi SRP Batcher và chỉ chuyển sang được luồng GPU Instancing nếu thỏa đồng thời cả 3 điều kiện:

1. Material bật cờ `Enable GPU Instancing` (`material.enableInstancing == true`).
2. Shader khai báo `#pragma multi_compile_instancing` và chuyển biến cần ghi đè ra khỏi `UnityPerMaterial` sang khối `UNITY_INSTANCING_BUFFER_START/END`.
3. Các đối tượng sử dụng cùng Mesh và cùng Material (không hỗ trợ trực tiếp `SkinnedMeshRenderer` nếu chưa nướng sang Vertex Animation Texture).

Nếu thiếu một trong các điều kiện trên (ví dụ gắn MPB lên biến vẫn nằm trong `UnityPerMaterial` dù Shader có bật instancing), Frame Debugger sẽ tách lệnh vẽ và rơi thẳng xuống luồng Non-SRP Non-Instanced chậm chạp.

---

## 3. Triển khai kiến trúc thực tế và kiểm chứng với NUnit

Hãy đặt bài toán vào một dự án game Action Adventure phong cách Stylized trên URP, nhắm tới mục tiêu giữ vững 60 FPS trên các thiết bị di động tầm trung. Màn chơi chứa hàng trăm vật thể tương tác như thùng gỗ, trụ năng lượng, cây cối và các đơn vị nhân vật dùng `SkinnedMeshRenderer`. Trong quá trình chơi, các đối tượng này cần liên tục chuyển đổi trạng thái hiển thị (bình thường, được nhắm mục tiêu, nhận sát thương, đóng băng) hoặc thay đổi dải màu pha trộn liên tục ở các đối tượng dùng Shader tùy biến trên Unity 6.3 trở lên.

Nếu tiếp tục dùng `renderer.material`, RAM native sẽ tăng liên tục mỗi lần sinh và hủy vật thể. Nếu dùng `MaterialPropertyBlock` đại trà trên Shader mặc định của URP, toàn bộ hệ thống sẽ rơi khỏi SRP Batcher, đẩy tải CPU Render Thread vượt ngân sách khung hình trên thiết bị di động.

Để giải quyết bài toán này mà vẫn đảm bảo logic cốt lõi có thể kiểm chứng độc lập bằng unit test mà không phụ thuộc vào graphics device thật, mình tách phần điều phối thành các class rõ ràng:

1. **`SharedMaterialVariantPool<TState, TMaterial>`:** Pure C# class tự viết để quản lý tập các `Material` dùng chung Shader Variant theo từng trạng thái hữu hạn. Thay vì nhân bản tài nguyên mới tại runtime, lớp này ánh xạ trạng thái sang đúng tham chiếu tài nguyên đã tạo sẵn, đảm bảo giữ nguyên `UnityPerMaterial` và hỗ trợ tốt cho cả `SkinnedMeshRenderer`.
2. **`ShaderUserValueColorPacker`:** Pure C# helper tự viết phục vụ cho hướng tiếp cận trên Unity 6.3+ (`MeshRenderer.SetShaderUserValue` / `SkinnedMeshRenderer.SetShaderUserValue`), đóng gói thông tin màu RGB (24-bit) cùng một giá trị cường độ hiệu ứng chuẩn hóa 8-bit vào đúng một số nguyên không dấu `uint` 32-bit truyền qua kênh `unity_RendererUserValue` trong khối `UnityPerDraw`.
3. **`MaterialPipelineDescriptor` và `SrpBatcherCompatibilityAdvisor`:** Hai pure C# class tự viết để mô tả cấu hình và kiểm tra tính tương thích SRP Batcher / GPU Instancing, giúp phát hiện sớm các trường hợp gắn `MaterialPropertyBlock` nhầm khiến đối tượng bị đẩy xuống Non-SRP fallback.
4. **`SrpSafeVisualPresenter`:** Component `MonoBehaviour` tự viết gắn trên Prefab, bao bọc `SharedMaterialVariantPool` để hoán đổi `sharedMaterial` theo `VisualState` và chủ động gỡ sạch `MaterialPropertyBlock` còn sót lại.

Dưới đây là toàn bộ phần cài đặt logic cốt lõi và bộ unit test bằng NUnit xác minh hành vi trên mọi kịch bản biên:

```csharp
using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

public enum VisualState
{
    Default = 0,
    Highlighted = 1,
    Damaged = 2,
    Frozen = 3
}

public enum RenderBatchingOutcome
{
    SrpBatcherActive,
    GpuInstancingActive,
    NonSrpFallbackPenalty
}

public sealed class MaterialPipelineDescriptor
{
    public bool IsSrpPipeline { get; }
    public bool IsShaderSrpBatcherCompatible { get; }
    public bool IsMaterialGpuInstancingEnabled { get; }
    public bool UsesInstancingBufferForOverride { get; }
    public bool HasMaterialPropertyBlock { get; }
    public bool IsSkinnedMesh { get; }

    public MaterialPipelineDescriptor(
        bool isSrpPipeline,
        bool isShaderSrpBatcherCompatible,
        bool isMaterialGpuInstancingEnabled,
        bool usesInstancingBufferForOverride,
        bool hasMaterialPropertyBlock,
        bool isSkinnedMesh)
    {
        IsSrpPipeline = isSrpPipeline;
        IsShaderSrpBatcherCompatible = isShaderSrpBatcherCompatible;
        IsMaterialGpuInstancingEnabled = isMaterialGpuInstancingEnabled;
        UsesInstancingBufferForOverride = usesInstancingBufferForOverride;
        HasMaterialPropertyBlock = hasMaterialPropertyBlock;
        IsSkinnedMesh = isSkinnedMesh;
    }
}

/// <summary>
/// Quản lý ánh xạ các trạng thái hiển thị hữu hạn sang tập SharedMaterial dựng sẵn,
/// giúp giữ nguyên SRP Batcher và tránh cấp phát bản sao Material tại runtime.
/// </summary>
public sealed class SharedMaterialVariantPool<TState, TMaterial>
    where TState : notnull
    where TMaterial : class
{
    private readonly Dictionary<TState, TMaterial> _variants;
    private readonly TMaterial _fallbackMaterial;

    public SharedMaterialVariantPool(TMaterial fallbackMaterial)
    {
        if (fallbackMaterial == null)
        {
            throw new ArgumentNullException(nameof(fallbackMaterial));
        }

        _fallbackMaterial = fallbackMaterial;
        _variants = new Dictionary<TState, TMaterial>();
    }

    public int RegisteredCount => _variants.Count;

    public void RegisterVariant(TState state, TMaterial sharedMaterial)
    {
        if (sharedMaterial == null)
        {
            throw new ArgumentNullException(nameof(sharedMaterial));
        }

        _variants[state] = sharedMaterial;
    }

    public TMaterial ResolveMaterial(TState state)
    {
        if (_variants.TryGetValue(state, out TMaterial matched))
        {
            return matched;
        }

        return _fallbackMaterial;
    }
}

/// <summary>
/// Đóng gói màu RGB 24-bit và cường độ hiệu ứng 8-bit vào một uint 32-bit duy nhất
/// để truyền qua SetShaderUserValue (Unity 6.3+) mà không phá vỡ SRP Batcher.
/// </summary>
public static class ShaderUserValueColorPacker
{
    public static uint PackColorAndIntensity(Color32 color, float normalizedIntensity)
    {
        if (float.IsNaN(normalizedIntensity))
        {
            normalizedIntensity = 0f;
        }

        float clamped = normalizedIntensity < 0f ? 0f : (normalizedIntensity > 1f ? 1f : normalizedIntensity);
        byte intensityByte = (byte)Math.Round(clamped * 255f);

        return (uint)color.r
            | ((uint)color.g << 8)
            | ((uint)color.b << 16)
            | ((uint)intensityByte << 24);
    }

    public static void UnpackColorAndIntensity(uint packedValue, out Color32 color, out float normalizedIntensity)
    {
        byte r = (byte)(packedValue & 0xFF);
        byte g = (byte)((packedValue >> 8) & 0xFF);
        byte b = (byte)((packedValue >> 16) & 0xFF);
        byte intensityByte = (byte)((packedValue >> 24) & 0xFF);

        color = new Color32(r, g, b, 255);
        normalizedIntensity = intensityByte / 255f;
    }
}

/// <summary>
/// Bộ đánh giá tương thích SRP Batcher và GPU Instancing cho cấu hình Renderer và Material trên URP/HDRP.
/// </summary>
public sealed class SrpBatcherCompatibilityAdvisor
{
    public RenderBatchingOutcome EvaluateOutcome(MaterialPipelineDescriptor descriptor)
    {
        if (descriptor == null)
        {
            throw new ArgumentNullException(nameof(descriptor));
        }

        bool canUseGpuInstancing = !descriptor.IsSkinnedMesh
            && descriptor.IsMaterialGpuInstancingEnabled
            && descriptor.UsesInstancingBufferForOverride;

        if (!descriptor.IsSrpPipeline || !descriptor.IsShaderSrpBatcherCompatible)
        {
            return canUseGpuInstancing
                ? RenderBatchingOutcome.GpuInstancingActive
                : RenderBatchingOutcome.NonSrpFallbackPenalty;
        }

        // Khi Renderer gắn MaterialPropertyBlock trên URP/HDRP, đối tượng bị loại khỏi SRP Batch.
        if (descriptor.HasMaterialPropertyBlock)
        {
            return canUseGpuInstancing
                ? RenderBatchingOutcome.GpuInstancingActive
                : RenderBatchingOutcome.NonSrpFallbackPenalty;
        }

        return RenderBatchingOutcome.SrpBatcherActive;
    }
}

/// <summary>
/// Component gắn trên Prefab thực tế để hoán đổi SharedMaterial theo trạng thái
/// và chủ động gỡ bỏ PropertyBlock nếu từng bị gắn nhầm từ code cũ.
/// </summary>
public sealed class SrpSafeVisualPresenter : MonoBehaviour
{
    [SerializeField] private Renderer _targetRenderer;
    [SerializeField] private Material _defaultMaterial;
    [SerializeField] private Material _highlightedMaterial;
    [SerializeField] private Material _damagedMaterial;
    [SerializeField] private Material _frozenMaterial;

    private SharedMaterialVariantPool<VisualState, Material> _pool;

    private void Awake()
    {
        if (_targetRenderer == null)
        {
            _targetRenderer = GetComponent<Renderer>();
        }

        if (_defaultMaterial == null && _targetRenderer != null)
        {
            _defaultMaterial = _targetRenderer.sharedMaterial;
        }

        if (_defaultMaterial == null)
        {
            Debug.LogError("[SrpSafeVisualPresenter] Thiếu Default Material hoặc Renderer.", this);
            return;
        }

        _pool = new SharedMaterialVariantPool<VisualState, Material>(_defaultMaterial);
        if (_highlightedMaterial != null) _pool.RegisterVariant(VisualState.Highlighted, _highlightedMaterial);
        if (_damagedMaterial != null) _pool.RegisterVariant(VisualState.Damaged, _damagedMaterial);
        if (_frozenMaterial != null) _pool.RegisterVariant(VisualState.Frozen, _frozenMaterial);
    }

    public void ApplyState(VisualState state)
    {
        if (_targetRenderer == null || _pool == null)
        {
            return;
        }

        // Đảm bảo không còn PropertyBlock sót lại làm vô hiệu hóa SRP Batcher
        if (_targetRenderer.HasPropertyBlock())
        {
            _targetRenderer.SetPropertyBlock(null);
        }

        _targetRenderer.sharedMaterial = _pool.ResolveMaterial(state);
    }
}

[TestFixture]
public sealed class SrpBatcherVariantTests
{
    [Test]
    public void SharedMaterialVariantPool_WhenResolvingRegisteredAndUnknownStates_ReusesExactReferences()
    {
        object defaultMat = new object();
        object highlightMat = new object();
        object frozenMat = new object();

        var pool = new SharedMaterialVariantPool<VisualState, object>(defaultMat);
        pool.RegisterVariant(VisualState.Highlighted, highlightMat);
        pool.RegisterVariant(VisualState.Frozen, frozenMat);

        // Kịch bản chuẩn: Trả về đúng tham chiếu SharedMaterial đã đăng ký, không tạo bản sao
        Assert.AreSame(highlightMat, pool.ResolveMaterial(VisualState.Highlighted));
        Assert.AreSame(frozenMat, pool.ResolveMaterial(VisualState.Frozen));

        // Kịch bản biên: Trạng thái chưa đăng ký phải quay về fallback an toàn
        Assert.AreSame(defaultMat, pool.ResolveMaterial(VisualState.Damaged));
        Assert.AreEqual(2, pool.RegisteredCount);
    }

    [Test]
    public void SharedMaterialVariantPool_WithNullArguments_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
        {
            _ = new SharedMaterialVariantPool<VisualState, object>(null);
        });

        var pool = new SharedMaterialVariantPool<VisualState, object>(new object());
        Assert.Throws<ArgumentNullException>(() =>
        {
            pool.RegisterVariant(VisualState.Damaged, null);
        });
    }

    [Test]
    public void ShaderUserValueColorPacker_WhenPackingAndUnpacking_PreservesChannelsAndHandlesBoundaries()
    {
        var inputColor = new Color32(180, 75, 240, 255);
        uint packed = ShaderUserValueColorPacker.PackColorAndIntensity(inputColor, 0.5f);

        ShaderUserValueColorPacker.UnpackColorAndIntensity(packed, out Color32 unpackedColor, out float unpackedIntensity);

        Assert.AreEqual(180, unpackedColor.r);
        Assert.AreEqual(75, unpackedColor.g);
        Assert.AreEqual(240, unpackedColor.b);
        Assert.AreEqual(0.5f, unpackedIntensity, 0.005f);

        // Kịch bản biên: Giá trị vượt ngưỡng [0..1] hoặc NaN phải được xử lý an toàn không bị tràn byte
        uint packedOver = ShaderUserValueColorPacker.PackColorAndIntensity(new Color32(10, 20, 30, 255), 1.8f);
        ShaderUserValueColorPacker.UnpackColorAndIntensity(packedOver, out _, out float overIntensity);
        Assert.AreEqual(1.0f, overIntensity, 0.001f);

        uint packedUnder = ShaderUserValueColorPacker.PackColorAndIntensity(new Color32(10, 20, 30, 255), -0.4f);
        ShaderUserValueColorPacker.UnpackColorAndIntensity(packedUnder, out _, out float underIntensity);
        Assert.AreEqual(0.0f, underIntensity, 0.001f);

        uint packedNaN = ShaderUserValueColorPacker.PackColorAndIntensity(new Color32(10, 20, 30, 255), float.NaN);
        ShaderUserValueColorPacker.UnpackColorAndIntensity(packedNaN, out _, out float nanIntensity);
        Assert.AreEqual(0.0f, nanIntensity, 0.001f);
    }

    [Test]
    public void SrpBatcherCompatibilityAdvisor_EvaluatesBatchingOutcomesAndNullInputAccurately()
    {
        var advisor = new SrpBatcherCompatibilityAdvisor();

        Assert.Throws<ArgumentNullException>(() =>
        {
            _ = advisor.EvaluateOutcome(null);
        });

        // Kịch bản 1: URP chuẩn, không dùng MPB -> Giữ nguyên SRP Batcher (kể cả SkinnedMeshRenderer)
        var cleanSkinnedUrp = new MaterialPipelineDescriptor(
            isSrpPipeline: true,
            isShaderSrpBatcherCompatible: true,
            isMaterialGpuInstancingEnabled: false,
            usesInstancingBufferForOverride: false,
            hasMaterialPropertyBlock: false,
            isSkinnedMesh: true);
        Assert.AreEqual(RenderBatchingOutcome.SrpBatcherActive, advisor.EvaluateOutcome(cleanSkinnedUrp));

        // Kịch bản 2: Gắn MPB lên Shader URP mặc định -> Mất SRP Batcher, rơi vào fallback
        var brokenUrpWithMpb = new MaterialPipelineDescriptor(
            isSrpPipeline: true,
            isShaderSrpBatcherCompatible: true,
            isMaterialGpuInstancingEnabled: true,
            usesInstancingBufferForOverride: false,
            hasMaterialPropertyBlock: true,
            isSkinnedMesh: false);
        Assert.AreEqual(RenderBatchingOutcome.NonSrpFallbackPenalty, advisor.EvaluateOutcome(brokenUrpWithMpb));

        // Kịch bản 3: Mesh lặp lại đủ cả 3 điều kiện (Instancing bật trên Material + UNITY_INSTANCING_BUFFER) -> GPU Instancing
        var gpuInstancedMesh = new MaterialPipelineDescriptor(
            isSrpPipeline: true,
            isShaderSrpBatcherCompatible: true,
            isMaterialGpuInstancingEnabled: true,
            usesInstancingBufferForOverride: true,
            hasMaterialPropertyBlock: true,
            isSkinnedMesh: false);
        Assert.AreEqual(RenderBatchingOutcome.GpuInstancingActive, advisor.EvaluateOutcome(gpuInstancedMesh));

        // Kịch bản biên: Quên bật Enable GPU Instancing trên Material hoặc dùng SkinnedMeshRenderer -> Rơi vào Non-SRP fallback
        var missingMaterialToggle = new MaterialPipelineDescriptor(
            isSrpPipeline: true,
            isShaderSrpBatcherCompatible: true,
            isMaterialGpuInstancingEnabled: false,
            usesInstancingBufferForOverride: true,
            hasMaterialPropertyBlock: true,
            isSkinnedMesh: false);
        Assert.AreEqual(RenderBatchingOutcome.NonSrpFallbackPenalty, advisor.EvaluateOutcome(missingMaterialToggle));

        var legacyNoInstancing = new MaterialPipelineDescriptor(
            isSrpPipeline: false,
            isShaderSrpBatcherCompatible: false,
            isMaterialGpuInstancingEnabled: false,
            usesInstancingBufferForOverride: false,
            hasMaterialPropertyBlock: true,
            isSkinnedMesh: false);
        Assert.AreEqual(RenderBatchingOutcome.NonSrpFallbackPenalty, advisor.EvaluateOutcome(legacyNoInstancing));
    }
}
```

### Lưu ý khi dùng `SetShaderUserValue` trong Shader HLSL trên Unity 6.3+ (`6000.3`)

Nếu dự án chạy từ Unity 6.3 trở lên và đi theo hướng đóng gói bit bằng `ShaderUserValueColorPacker`, ở phía C# chúng ta truyền giá trị 32-bit thông qua `MeshRenderer.SetShaderUserValue(packed)` hoặc `SkinnedMeshRenderer.SetShaderUserValue(packed)` (lưu ý API này chưa có trên Unity 6.0 LTS `6000.0`). Ở phía Custom HLSL hoặc Custom Function Node trong Shader Graph, giá trị được đọc trực tiếp qua biến hệ thống `unity_RendererUserValue` mà không đụng vào `UnityPerMaterial`:

```hlsl
// Lưu ý: Color32 phía C# ở không gian sRGB. Nếu dự án chạy Linear Color Space (mặc định URP),
// cần truyền color.linear từ C# hoặc gọi SRGBToLinear() trong Core.hlsl để màu không bị bạc.
uint packed = unity_RendererUserValue;
float3 srgbTint = float3(
    (float)(packed & 0xFF),
    (float)((packed >> 8) & 0xFF),
    (float)((packed >> 16) & 0xFF)
) * (1.0 / 255.0);
float3 linearTint = SRGBToLinear(srgbTint);
float effectIntensity = (float)((packed >> 24) & 0xFF) * (1.0 / 255.0);
```

Cần lưu ý thêm rằng giá trị từ `SetShaderUserValue` chỉ tồn tại ở runtime (không serialize vào file Scene hay Prefab) và sẽ tự động trả về `0` khi chạy dưới Built-in Render Pipeline hoặc trong lúc bake Lightmap.

---

## 4. Bảng so sánh đánh đổi kỹ thuật (Trade-off)

Không có phương pháp tùy biến hiển thị nào là hoàn hảo cho mọi trường hợp. Dưới đây là sự đánh đổi thực tế giữa 4 phương án khi vận hành dự án trên URP:

| Tiêu chí so sánh | MPB trên Shader UnityPerMaterial | Hoán đổi SharedMaterial | GPU Instancing + MPB | SetShaderUserValue (Unity 6.3+) / Vertex Color |
| --- | --- | --- | --- | --- |
| **Tác động tới SRP Batcher** | Phá vỡ hoàn toàn SRP Batch trên object gắn MPB | Bảo toàn 100% SRP Batcher khi chung Shader Variant | Tách khỏi SRP Batcher, chỉ gộp qua GPU Instancing nếu đủ 3 điều kiện | Bảo toàn 100% SRP Batcher (dữ liệu đi qua `UnityPerDraw` / Mesh) |
| **Cấp phát bộ nhớ Material** | 0 bản sao Material mới | Tốn thêm vài KB cho các Material asset tạo sẵn | 0 bản sao Material mới | 0 bản sao Material mới |
| **Hỗ trợ SkinnedMeshRenderer** | Có, nhưng bị đẩy về Non-SRP Fallback chậm CPU | Hỗ trợ tốt, vẫn giữ nguyên SRP Batcher | Không hỗ trợ gốc nếu không nướng Vertex Animation Texture | `SetShaderUserValue` trên Unity 6.3+ hỗ trợ trực tiếp `SkinnedMeshRenderer` |
| **Độ linh hoạt biến thiên** | Tùy biến liên tục bất kỳ tham số nào mỗi frame | Chỉ phù hợp cho tập trạng thái hữu hạn (3 - 10 trạng thái) | Tùy biến liên tục độc lập cho hàng ngàn bản sao cùng Mesh | Bị giới hạn dung lượng (32-bit `uint` cho `SetShaderUserValue`) |
| **Chi phí kỹ thuật bảo trì** | Thấp, nhưng hại CPU Render Thread nếu lạm dụng | Rất thấp, tận dụng ngay Shader URP chuẩn có sẵn | Trung bình, phải bật `Enable GPU Instancing` và dùng `UNITY_INSTANCING_BUFFER` | Cần đóng gói bit, chuyển đổi sRGB/Linear hoặc sửa Mesh/Shader tùy biến |
| **Ngữ cảnh phù hợp nhất** | Số lượng object cực ít không ảnh hưởng CPU Render Thread | Đổi trạng thái nhân vật, highlight tương tác, hiệu ứng hữu hạn | Hàng trăm hoặc hàng ngàn vật thể cùng Mesh (cỏ, đạn, prop) | Dự án Unity 6.3+ cần biến thiên màu/cường độ nhẹ mà vẫn giữ SRP Batcher |

---

## 5. Đúc kết kinh nghiệm khi vận hành dự án trên URP

Quá trình nâng cấp từ Built-in Render Pipeline sang URP đòi hỏi chúng ta phải điều chỉnh lại một số thói quen tối ưu hóa cũ vốn đã ăn sâu từ nhiều năm trước:

1. **Không mang máy móc thói quen Built-in sang URP:** `MaterialPropertyBlock` là giải pháp rất tốt để thay thế `renderer.material` trên Built-in pipeline, nhưng trên URP nó là nguyên nhân phổ biến âm thầm triệt tiêu hiệu quả của SRP Batcher. Luôn kiểm tra tab Rendering trong Frame Debugger sau khi áp dụng bất kỳ cơ chế đổi màu hay hiệu ứng nào lên nhiều đối tượng.
2. **Đừng ngại dùng nhiều SharedMaterial trên URP:** Trái với nỗi lo tăng SetPass Call trên pipeline cũ, SRP Batcher được thiết kế để gánh hàng chục hoặc hàng trăm `Material` khác nhau cực kỳ nhẹ nhàng miễn là chúng chia sẻ cùng một Shader Variant. Với các hiệu ứng có trạng thái rời rạc, việc tạo sẵn vài `Material` và hoán đổi `sharedMaterial` vừa sạch bộ nhớ, vừa dễ bảo trì hơn nhiều so với việc viết Shader tùy biến phức tạp.
3. **Làm sạch PropertyBlock khi tái sử dụng Object Pool:** Nếu một đối tượng trong Pool từng có lúc dùng `MaterialPropertyBlock`, đừng chỉ gọi `block.Clear()` mà hãy gọi tường minh `renderer.SetPropertyBlock(null)` khi trả về Pool. Chỉ một cờ `HasPropertyBlock()` còn sót lại cũng đủ để tách đối tượng đó khỏi SRP Batch trong suốt phần còn lại của màn chơi.
