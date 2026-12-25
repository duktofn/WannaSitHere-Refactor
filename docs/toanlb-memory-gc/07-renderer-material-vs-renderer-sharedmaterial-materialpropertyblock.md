---
title: "Renderer.material vs Renderer.sharedMaterial: Bẫy rò rỉ bộ nhớ, phá vỡ Batching và giải pháp MaterialPropertyBlock"
url: https://toanlb.dev/posts/renderer-material-vs-renderer-sharedmaterial-materialpropertyblock/
date: 2026-11-03
reading_time: "~14 phút đọc"
tags: [rendering-shader, memory-garbage-collection]
---

# Renderer.material vs Renderer.sharedMaterial: Bẫy rò rỉ bộ nhớ, phá vỡ Batching và giải pháp MaterialPropertyBlock

> Nguồn: https://toanlb.dev/posts/renderer-material-vs-renderer-sharedmaterial-materialpropertyblock/  
> Ngày đăng: 3 Nov, 2026 • ~14 phút đọc

Trong các dự án game Unity, đặc biệt là thể loại Action RPG hoặc Roguelike sinh tồn với hàng trăm quái vật cùng xuất hiện trên màn hình, chúng ta thường xuyên đối mặt với yêu cầu xử lý hiệu ứng thị giác theo thời gian thực: quái vật chớp trắng khi trúng đòn (hit flash), đổi màu rực đỏ khi dính hiệu ứng thiêu đốt, hoặc chuyển sang sắc tím khi trúng độc.

Phản xạ tự nhiên và tiện tay nhất của lập trình viên là viết một đoạn mã ngắn bên trong component nhận sát thương để đổi màu:

```csharp
using UnityEngine;

public class MonsterHitReceiver : MonoBehaviour
{
    public void ApplyHitFlash()
    {
        // Cách viết tiện tay ban đầu: truy cập thẳng vào property material
        GetComponent<Renderer>().material.color = Color.white;
    }
}
```

Khi chạy thử nghiệm với một vài quái vật đơn lẻ trong Scene kiểm thử, đoạn code trên hoạt động mượt mà ở mức 60 FPS. Tuy nhiên, khi đưa tính năng này vào môi trường production với những đợt sóng hàng trăm quái vật tràn vào cùng lúc, những hiện tượng bất thường bắt đầu xuất hiện:

1. Chỉ số Batches (Draw Calls) trên cửa sổ Game Stats tăng vọt từ vài chục lên hàng trăm lệnh vẽ, khiến tốc độ khung hình tụt dốc nghiêm trọng.
2. Khi đợt sóng kết thúc và các quái vật bị tiêu hủy bằng `Destroy(gameObject)`, bộ nhớ RAM hiển thị trên Unity Profiler không hề giảm xuống. Hàng trăm bản ghi mang tên `Material (Instance)` tiếp tục tích tụ trong danh mục Memory Profiler cho đến khi thiết bị di động cạn kiệt bộ nhớ và văng game đột ngột.

Tại sao một thuộc tính tưởng chừng vô hại như `Renderer.material` lại có thể kéo theo cả chuỗi rắc rối về hiệu năng và rò rỉ bộ nhớ như vậy? Sự khác biệt cốt lõi giữa `Renderer.material` và `Renderer.sharedMaterial` nằm ở đâu? Và đâu là giải pháp chuẩn mực để tùy biến thuộc tính cho từng đối tượng mà vẫn giữ nguyên số lượng [Draw Call](https://toanlb.dev/posts/draw-call-nhieu-co-dong-nghia-game-cham-diem-nghen-gpu/) tối thiểu?

---

## 1. Bản chất Engine: Cơ chế Copy-on-Access và cái giá đắt của Renderer.material

Để hiểu vì sao `Renderer.material` lại gây ra vấn đề, chúng ta cần bóc tách cách thức mà Unity Engine quản lý tài nguyên Material giữa tầng C# Managed Shell và tầng C++ Native Core.

```mermaid
flowchart LR
    subgraph TrapPath["Nhánh 1: Truy cập Renderer.material"]
        direction TB
        A["renderer.material"] -->|"Getter kích hoạt ngầm"| B["Instantiate Material mới"]
        B -->|"Cấp phát C++ Native Heap"| C["Material Instance riêng"]
        C -->|"Con trỏ Material khác nhau"| D["Phá vỡ Batching / Tăng Draw Call"]
        C -->|"Destroy GameObject"| E["Rò rỉ Native Memory"]
    end
    subgraph OptimalPath["Nhánh 2: Dùng MaterialPropertyBlock"]
        direction TB
        F["MaterialPropertyBlock"] -->|"Ghi đè giá trị tại Renderer"| G["Dùng chung Shared Material gốc"]
        G -->|"Cùng Shader & Buffer"| H["Giữ nguyên GPU Instancing"]
        G -->|"Destroy GameObject"| I["0 Cấp phát mới / 0 Rò rỉ RAM"]
    end
```

### Cơ chế sao chép ngầm khi truy cập (Copy-on-Access)

Khi nhìn vào cú pháp C#, `renderer.material` trông giống như một property getter đơn giản trả về tham chiếu có sẵn. Nhưng trong mã nguồn C++ của Unity Engine, getter này thực hiện một hành vi hoàn toàn khác:

- Khi chúng ta truy cập `renderer.material` lần đầu tiên, Unity kiểm tra xem Renderer hiện tại đang trỏ vào Material gốc hay đã có một bản sao riêng.
- Nếu Renderer đang trỏ vào Material gốc được chia sẻ (`sharedMaterial`), Unity sẽ âm thầm gọi hàm nhân bản nội bộ `Instantiate(material)` để tạo ra một đối tượng `Material (Instance)` hoàn toàn mới trên vùng nhớ C++ Native Heap.
- Renderer sau đó được chuyển hướng để trỏ vào bản sao mới này. Mọi thay đổi về màu sắc, giá trị float hay texture sau đó chỉ tác động lên bản sao của riêng đối tượng đó.

Cơ chế này mang lại sự tiện lợi ban đầu vì nó ngăn việc một đối tượng vô tình làm thay đổi màu sắc của toàn bộ các đối tượng khác trong game. Tuy nhiên, cái giá phải trả về mặt hiệu năng là rất lớn.

### Hai cái bẫy kỹ thuật của Renderer.material

#### Bẫy thứ nhất: Rò rỉ bộ nhớ Native C++ (Orphaned Native Memory)

Trong Unity, lớp `Material` kế thừa từ `UnityEngine.Object`. Mọi đối tượng thuộc lớp này đều có hai phần: một vỏ bọc mỏng (wrapper shell) trên C# [Managed Heap](https://toanlb.dev/posts/tai-sao-gc-da-thu-gom-nhung-ram-khong-giam-heap-fragmentation/) và cấu trúc dữ liệu thực tế (chứa shader state, texture binding, uniform buffers) nằm hoàn toàn trên C++ Native Heap.

Khi một quái vật bị tiêu diệt và chúng ta gọi `Destroy(gameObject)`, Unity sẽ hủy GameObject, Transform và component `Renderer`. Tuy nhiên, bản sao `Material (Instance)` do getter ngầm sinh ra **hoàn toàn không bị hủy tự động theo GameObject**:

- Bộ thu gom rác (Garbage Collector) của C# chỉ dọn dẹp các đối tượng trên Managed Heap. GC không thể tự ý giải phóng tài nguyên trên C++ Native Heap.
- Bản sao `Material (Instance)` lúc này trở thành một tài nguyên mồ côi (orphaned asset) trôi nổi trong bộ nhớ RAM native.
- Tài nguyên này chỉ được thu hồi trong hai trường hợp: lập trình viên chủ động gọi `Destroy(renderer.material)` trước khi hủy đối tượng, hoặc khi toàn bộ Scene được dỡ bỏ và Unity gọi lệnh quét `Resources.UnloadUnusedAssets()`.

Trong các tựa game sinh tồn liên tục sinh quái và hủy quái trong một Scene duy nhất, việc mỗi con quái sinh ra một bản sao Material mà không được dọn dẹp sẽ khiến bộ nhớ native phình to liên tục, dẫn đến hiện tượng Out-Of-Memory (OOM) làm sập game trên thiết bị di động.

#### Bẫy thứ hai: Phá vỡ triệt để các cơ chế Batching

Tất cả các cơ chế tối ưu lệnh vẽ trong Unity (Dynamic Batching, GPU Instancing, và [SRP Batcher](https://toanlb.dev/posts/static-batching-gpu-instancing-srp-batcher-ban-chat-va-trade-off/) trong URP/HDRP) đều dựa trên một nguyên lý cốt lõi: **Gom các đối tượng sử dụng cùng chung một Material hoặc chung một Shader Memory Layout lại để gửi đến GPU trong một lần xử lý duy nhất**.

Khi 100 quái vật cùng loại xuất hiện trên màn hình, nếu chúng dùng chung một Material gốc, GPU có thể vẽ toàn bộ đàn quái chỉ với 1 hoặc một vài Draw Call. Nhưng ngay thời điểm đoạn code gán màu qua `renderer.material` được thực thi cho từng con quái:

- Mỗi con quái giờ đây nắm giữ một con trỏ Material Native riêng biệt với ID bộ nhớ khác nhau.
- Pipeline kết luận rằng trạng thái render (Render State) của các đối tượng này đã bị phân mảnh.
- GPU buộc phải đổi trạng thái liên tục giữa từng đối tượng (Material State Switching), biến 1 lệnh vẽ tập trung thành 100 lệnh vẽ riêng biệt. Hiện tượng này làm CPU quá tải ở công đoạn gửi lệnh (Draw Call Submission Overhead) và gây tụt FPS ngay lập tức.

---

## 2. Renderer.sharedMaterial: Dùng chung tài nguyên và nguy cơ làm bẩn Asset gốc

Ngược lại với `Renderer.material`, thuộc tính `Renderer.sharedMaterial` trả về chính xác tham chiếu tới Material Asset gốc đang được lưu trong thư mục dự án (`.mat` file) hoặc nạp từ AssetBundle/[Addressables](https://toanlb.dev/posts/resources-assetbundle-sang-addressables-thay-doi-cong-cu-hay-tu-duy/).

```csharp
using UnityEngine;

public class SharedMaterialExample : MonoBehaviour
{
    public void ChangeSharedColor()
    {
        // Truy cập trực tiếp vào Material gốc được chia sẻ
        Renderer rend = GetComponent<Renderer>();
        rend.sharedMaterial.color = Color.red;
    }
}
```

### Ưu điểm của sharedMaterial

- **Không sinh bản sao:** Việc truy cập và đọc thuộc tính hoàn toàn không tạo thêm bất kỳ đối tượng nào trên C++ Native Heap.
- **Bảo toàn Batching:** Tất cả các đối tượng trỏ chung vào `sharedMaterial` vẫn duy trì cùng một Render State, giúp pipeline dễ dàng gộp lệnh vẽ qua GPU Instancing hoặc SRP Batcher.

### Cạm bẫy khi ghi đè dữ liệu trên sharedMaterial

Khi chúng ta thực hiện thao tác gán giá trị (setter) lên `sharedMaterial`, mã nguồn đang thay đổi trực tiếp trạng thái của file Material gốc:

1. **Hiệu ứng dây chuyền ngoài ý muốn:** Mọi GameObject khác trong Scene (và thậm chí các Prefab chưa được sinh ra trong Project) nếu đang gắn Material này đều sẽ lập tức bị đổi sang màu sắc mới. Nếu chúng ta chỉ muốn làm một con quái bị trúng độc chuyển sang màu tím, toàn bộ 200 con quái khác trên màn hình cũng sẽ đồng loạt biến thành màu tím.
2. **Làm bẩn dữ liệu trên ổ đĩa (Asset Dirtying trong Editor):** Khi chạy game trong Unity Editor, nếu can thiệp vào `sharedMaterial`, Unity sẽ đánh dấu file asset `.mat` trên ổ cứng là bị thay đổi (dirty). Khi dừng chạy game, giá trị màu sắc bị đổi đó có thể được lưu vĩnh viễn vào file asset, dẫn đến nguy cơ commit nhầm dữ liệu cấu hình sai lệch lên hệ thống quản lý mã nguồn Git.

---

## 3. Giải pháp tối ưu: Làm chủ MaterialPropertyBlock

Vậy làm thế nào để đáp ứng bài toán thực tế: mỗi đối tượng quái vật cần có một màu sắc hoặc thông số hiển thị độc lập, nhưng không được phép sinh thêm Material bản sao trong RAM và không được phá vỡ Batching của GPU?

Giải pháp chuẩn mực của Unity Engine cho bài toán này chính là **`MaterialPropertyBlock`**.

```mermaid
flowchart TD
    subgraph GPUInstancingWorkflow["Luồng xử lý với MaterialPropertyBlock & GPU Instancing"]
        direction TB
        MPB["MaterialPropertyBlock (Key-Value Buffer)"] -->|"Gắn vào từng Renderer"| R1["Renderer Quái 1 (Màu Trắng)"]
        MPB -->|"Gắn vào từng Renderer"| R2["Renderer Quái 2 (Màu Tím)"]
        MPB -->|"Gắn vào từng Renderer"| R3["Renderer Quái N (Màu Đỏ)"]
        R1 & R2 & R3 -->|"Tham chiếu chung"| Mat["Shared Material Duy Nhất"]
        Mat -->|"Nạp Shader Uniform Array"| GPU["GPU Instancing Buffer: Vẽ trong 1 Draw Call"]
    end
```

### Bản chất của MaterialPropertyBlock là gì?

`MaterialPropertyBlock` không phải là một Material. Nó thực chất là một bảng dữ liệu nhỏ (key-value property table) được lưu trữ ngay trên component `Renderer` ở tầng C++.

Khi render đối tượng, quy trình diễn ra như sau:

1. Render Pipeline nạp Material gốc (`sharedMaterial`) để thiết lập shader, pass render, blend mode và các texture dùng chung.
2. Trước khi phát lệnh vẽ cho một đối tượng cụ thể, pipeline sẽ kiểm tra xem `Renderer` của đối tượng đó có gắn `MaterialPropertyBlock` hay không.
3. Nếu có, các thông số nằm trong block (như màu sắc, độ bóng, offset texture) sẽ được ghi đè tạm thời vào constant buffer của GPU dành riêng cho đối tượng đó.
4. **Không có bất kỳ Material bản sao nào được tạo ra trong bộ nhớ.**

Đặc biệt, nếu Shader của dự án được viết theo chuẩn GPU Instancing (sử dụng macro `UNITY_INSTANCING_BUFFER`), GPU có thể nạp toàn bộ danh sách các thông số từ `MaterialPropertyBlock` của hàng trăm đối tượng vào một mảng bộ nhớ (Uniform Array) và vẽ toàn bộ chúng chỉ trong **đúng 1 Draw Call duy nhất**.

---

## 4. Code minh họa thực tế & Kiểm chứng tự động qua Unit Test

Chúng ta hãy xây dựng một giải pháp thực tế để xử lý hiệu ứng chớp trắng (Hit Flash Effect) khi quái vật nhận sát thương trong một game Action RPG.

### Thiết kế hệ thống: Quản lý biến đổi màu sắc an toàn

Để tránh việc cấp phát rác trên Managed Heap, chúng ta cần tuân thủ hai quy tắc kỹ thuật sống còn:

1. **Cache Property ID:** Không truyền chuỗi string như `"_BaseColor"` vào các hàm set giá trị của MaterialPropertyBlock trong vòng lặp game. Việc này sẽ kích hoạt hàm băm chuỗi (string hashing) làm tốn CPU. Hãy chuyển đổi tên property thành số nguyên `int` một lần duy nhất bằng `Shader.PropertyToID()`.
2. **Tái sử dụng instance MaterialPropertyBlock:** Không gọi `new MaterialPropertyBlock()` mỗi khi quái vật bị trúng đòn. Việc tạo mới liên tục sẽ xả rác ra Managed Heap và kích hoạt Garbage Collector. Hãy sử dụng một biến tĩnh dùng chung hoặc tái sử dụng biến thành viên trên mỗi component.

Dưới đây là phần triển khai lớp điều phối hiệu ứng và bộ kiểm thử tự động NUnit:

```csharp
using System;
using NUnit.Framework;
using UnityEngine;

/// <summary>
/// Đại diện cho trạng thái nội suy màu sắc hiệu ứng của một thực thể.
/// Thiết kế dưới dạng pure C# class để dễ dàng kiểm thử độc lập mà không cần môi trường Graphics thật.
/// </summary>
public sealed class HitFlashColorState
{
    private readonly Color _defaultColor;
    private readonly Color _flashColor;
    private readonly float _duration;
    private float _elapsedTime;

    public HitFlashColorState(Color defaultColor, Color flashColor, float duration)
    {
        if (duration <= 0f)
        {
            throw new ArgumentException("Thời gian hiệu ứng flash phải lớn hơn 0.", nameof(duration));
        }

        _defaultColor = defaultColor;
        _flashColor = flashColor;
        _duration = duration;
        _elapsedTime = duration; // Khởi tạo ở trạng thái đã hoàn tất
    }

    public bool IsFlashing => _elapsedTime < _duration;
    public Color CurrentColor { get; private set; }

    public void TriggerFlash()
    {
        _elapsedTime = 0f;
        CurrentColor = _flashColor;
    }

    public void Update(float deltaTime)
    {
        if (!IsFlashing)
        {
            CurrentColor = _defaultColor;
            return;
        }

        if (deltaTime < 0f)
        {
            deltaTime = 0f;
        }

        _elapsedTime += deltaTime;
        if (_elapsedTime >= _duration)
        {
            _elapsedTime = _duration;
            CurrentColor = _defaultColor;
        }
        else
        {
            // Nội suy mượt mà từ màu chớp trở về màu gốc
            float progress = _elapsedTime / _duration;
            CurrentColor = Color.Lerp(_flashColor, _defaultColor, progress);
        }
    }
}

/// <summary>
/// Component thực tế gắn trên Prefab quái vật trong game.
/// Kết hợp MaterialPropertyBlock dùng chung và cache Property ID tĩnh để đạt 0 GC Alloc trong vòng lặp game.
/// </summary>
public class MonsterHitFlashPresenter : MonoBehaviour
{
    private static readonly int BaseColorPropertyId = Shader.PropertyToID("_BaseColor");
    private static MaterialPropertyBlock _sharedBlock;

    private Renderer _renderer;
    private HitFlashColorState _flashState;

    private void Awake()
    {
        _renderer = GetComponent<Renderer>();
        _sharedBlock ??= new MaterialPropertyBlock();
        _flashState = new HitFlashColorState(Color.white, Color.red, 0.15f);
    }

    public void OnTakeDamage()
    {
        _flashState.TriggerFlash();
        ApplyColorToRenderer();
    }

    private void Update()
    {
        if (_flashState.IsFlashing)
        {
            _flashState.Update(Time.deltaTime);
            ApplyColorToRenderer();
        }
    }

    private void ApplyColorToRenderer()
    {
        if (_renderer == null)
        {
            return;
        }

        _sharedBlock ??= new MaterialPropertyBlock();
        _renderer.GetPropertyBlock(_sharedBlock);
        _sharedBlock.SetColor(BaseColorPropertyId, _flashState.CurrentColor);
        _renderer.SetPropertyBlock(_sharedBlock);
    }
}

[TestFixture]
public sealed class HitFlashColorStateTests
{
    [Test]
    public void Constructor_WithInvalidDuration_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
        {
            _ = new HitFlashColorState(Color.white, Color.red, 0f);
        });

        Assert.Throws<ArgumentException>(() =>
        {
            _ = new HitFlashColorState(Color.white, Color.red, -1f);
        });
    }

    [Test]
    public void TriggerFlash_SetsIsFlashingToTrue_AndAppliesFlashColor()
    {
        var defaultColor = new Color(0.2f, 0.2f, 0.2f, 1f);
        var flashColor = Color.white;
        var state = new HitFlashColorState(defaultColor, flashColor, duration: 0.2f);

        Assert.IsFalse(state.IsFlashing);

        state.TriggerFlash();

        Assert.IsTrue(state.IsFlashing);
        Assert.AreEqual(flashColor.r, state.CurrentColor.r, 0.001f);
        Assert.AreEqual(flashColor.g, state.CurrentColor.g, 0.001f);
        Assert.AreEqual(flashColor.b, state.CurrentColor.b, 0.001f);
    }

    [Test]
    public void Update_ProgressesInterpolation_AndRestoresDefaultColorWhenFinished()
    {
        var defaultColor = Color.black;
        var flashColor = Color.white;
        float duration = 1.0f;
        var state = new HitFlashColorState(defaultColor, flashColor, duration);

        state.TriggerFlash();

        // Cập nhật nửa thời gian: màu sắc phải ở ngưỡng giữa (0.5)
        state.Update(0.5f);
        Assert.IsTrue(state.IsFlashing);
        Assert.AreEqual(0.5f, state.CurrentColor.r, 0.01f);

        // Cập nhật vượt ngưỡng thời gian: trở về màu gốc hoàn toàn
        state.Update(0.6f);
        Assert.IsFalse(state.IsFlashing);
        Assert.AreEqual(defaultColor.r, state.CurrentColor.r, 0.001f);
        Assert.AreEqual(defaultColor.g, state.CurrentColor.g, 0.001f);
        Assert.AreEqual(defaultColor.b, state.CurrentColor.b, 0.001f);
    }

    [Test]
    public void TriggerFlash_WhenCalledConsecutively_ResetsTimerAndMaintainsFlash()
    {
        var defaultColor = Color.black;
        var flashColor = Color.red;
        var state = new HitFlashColorState(defaultColor, flashColor, duration: 1.0f);

        state.TriggerFlash();
        state.Update(0.8f); // Đã trôi qua 80% thời gian

        // Bị dính đòn lần 2 trước khi hiệu ứng cũ kết thúc
        state.TriggerFlash();

        Assert.IsTrue(state.IsFlashing);
        Assert.AreEqual(flashColor.r, state.CurrentColor.r, 0.001f);
        Assert.AreEqual(flashColor.g, state.CurrentColor.g, 0.001f);
    }

    [Test]
    public void Update_WithNegativeDeltaTime_DoesNotBreakState()
    {
        var defaultColor = Color.white;
        var flashColor = Color.red;
        var state = new HitFlashColorState(defaultColor, flashColor, duration: 0.5f);

        state.TriggerFlash();
        state.Update(-0.1f);

        Assert.IsTrue(state.IsFlashing);
        Assert.AreEqual(flashColor.r, state.CurrentColor.r, 0.001f);
    }
}
```

---

## 5. Bảng so sánh Cái Được vs Cái Mất (Trade-off)

Không có một phương pháp nào là hoàn hảo cho mọi trường hợp. Bảng dưới đây tóm tắt những đánh đổi kỹ thuật then chốt giữa 3 cách tiếp cận:

| Tiêu chí so sánh | Renderer.material | Renderer.sharedMaterial | MaterialPropertyBlock |
| --- | --- | --- | --- |
| **Cấp phát bộ nhớ C++ Native** | Tự động nhân bản Material mới trên RAM | 0 cấp phát mới (dùng chung asset gốc) | 0 cấp phát Material mới (chỉ lưu buffer nhỏ) |
| **Ảnh hưởng tới Batching** | Phá vỡ hoàn toàn, tăng vọt Draw Calls | Tối ưu tốt cho GPU Instancing / SRP Batcher | Tương thích hoàn hảo với GPU Instancing |
| **Tùy biến thuộc tính từng đối tượng** | Có (độc lập hoàn toàn) | Không (ảnh hưởng tới toàn bộ đối tượng khác) | Có (độc lập trên từng Renderer cụ thể) |
| **Rủi ro rò rỉ bộ nhớ khi Destroy** | Rất cao nếu không chủ động Destroy thủ công | Không có rủi ro | Không có rủi ro rò rỉ bộ nhớ |
| **Rủi ro làm bẩn dữ liệu trên ổ cứng** | Không | Rất cao khi chỉnh sửa trong Unity Editor | Không có rủi ro làm bẩn asset gốc |
| **Độ phức tạp khi viết mã** | Cực kỳ đơn giản, chỉ cần 1 dòng lệnh | Rất đơn giản, chỉ cần 1 dòng lệnh | Cần tạo buffer và cache Property ID |
| **Tình huống sử dụng phù hợp nhất** | Đối tượng đặc thù đơn lẻ, sống suốt Scene | Đọc thông số tĩnh, hoặc thay đổi toàn cục | Hàng loạt thực thể cần đổi màu, quái, đạn |

---

## 6. Đúc kết kinh nghiệm: Tư duy kiến trúc đồ họa khi phát triển game quy mô lớn

Sự khác biệt giữa một lập trình viên mới tiếp cận Unity và một kỹ sư giàu kinh nghiệm thực tế không nằm ở việc nhớ tên hàm, mà nằm ở việc nhìn thấu **cái giá vận hành của từng dòng lệnh dưới tầng Engine**:

1. **Ý thức về chi phí gửi lệnh GPU (Draw Call Overhead):** Một dòng lệnh đổi màu tiện tay có thể phá vỡ hoàn toàn công sức tối ưu hóa GPU Instancing của cả đội ngũ kỹ thuật. Trước khi chạm vào bất kỳ thuộc tính vật liệu nào trên Renderer, hãy tự hỏi: Thao tác này có khiến đối tượng bị tách khỏi batch hiện tại hay không?
2. **Kiểm soát vòng đời tài nguyên C++ Native:** Nhớ rằng `UnityEngine.Object` không tuân theo quy tắc thu gom tự động của C# Garbage Collector. Bất kỳ asset nào được sinh ra ngầm đều cần có một chiến lược giải phóng tường minh hoặc tốt nhất là ngăn chặn việc sinh ra ngay từ đầu.
3. **Ưu tiên giải pháp MaterialPropertyBlock:** Trong mọi hệ thống cần thay đổi thuộc tính hiển thị theo thời gian thực (hiệu ứng trúng đòn, thanh máu hiển thị trên đầu nhân vật, các biến thể màu sắc ngẫu nhiên của môi trường), `MaterialPropertyBlock` kết hợp với `Shader.PropertyToID` là lựa chọn chuẩn mực để vừa đạt được tính linh hoạt vừa bảo toàn hiệu năng tối đa cho dự án.
