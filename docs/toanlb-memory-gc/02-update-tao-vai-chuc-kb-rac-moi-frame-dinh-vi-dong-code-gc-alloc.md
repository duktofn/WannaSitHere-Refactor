---
title: "Update đang tạo ra vài chục KB rác mỗi frame: Làm sao để định vị chính xác dòng code gây GC Alloc?"
url: https://toanlb.dev/posts/update-tao-vai-chuc-kb-rac-moi-frame-dinh-vi-dong-code-gc-alloc/
date: 2026-10-24
reading_time: "~18 phút đọc"
tags: [memory-garbage-collection]
---

# Update đang tạo ra vài chục KB rác mỗi frame: Làm sao để định vị chính xác dòng code gây GC Alloc?

> Nguồn: https://toanlb.dev/posts/update-tao-vai-chuc-kb-rac-moi-frame-dinh-vi-dong-code-gc-alloc/  
> Ngày đăng: 24 Oct, 2026 • ~18 phút đọc

Khi phát triển một dự án game quy mô vừa và lớn, đặc biệt là các thể loại Action RPG, bắn súng góc nhìn trên xuống hay Roguelike với hàng trăm thực thể cùng chuyển động, có một tình huống suy giảm hiệu năng rất phổ biến nhưng lại cực kỳ khó chịu:

Bật Unity Profiler lên quan sát, chúng ta thấy thanh CPU Usage xuất hiện marker `Update.ScriptRunBehaviourUpdate` và cột `GC Alloc` đều đặn nhảy lên từ 20 KB đến 50 KB mỗi frame. Ở tốc độ 60 FPS, chỉ sau đúng một giây, vòng lặp game đã thải ra từ 1.2 MB đến 3 MB rác bộ nhớ trên [Managed Heap](https://toanlb.dev/posts/tai-sao-gc-da-thu-gom-nhung-ram-khong-giam-heap-fragmentation/). Cứ sau 4 đến 5 giây, bộ nhớ đầy và kích hoạt một đợt GC Spike, khiến Main Thread bị đóng băng từ 50ms đến 100ms, tạo ra hiện tượng giật khựng định kỳ đứt quãng trải nghiệm của người chơi.

Vấn đề nan giải là: Marker `Update.ScriptRunBehaviourUpdate` là một sample gộp chung toàn bộ các phương thức `Update()` của tất cả `MonoBehaviour` đang hoạt động trong Scene. Dự án lúc này đang có hơn 100 class khác nhau (từ AI, Combat, Radar, Camera, cho đến UI và Audio). Nếu đi đọc dò từng dòng code trong hàng trăm class đó để tìm xem chỗ nào đang gọi từ khóa `new` hay gây boxing, chúng ta sẽ rơi vào cảnh mò kim đáy bể.

Bài này tập trung vào việc tìm dòng code gây cấp phát. [Cẩm nang quản lý bộ nhớ Unity](https://toanlb.dev/tags/memory-garbage-collection/) nối bước này với cách đọc GC Spike và theo dõi RAM.

---

## 1. Cạm bẫy Deep Profile: Khi công cụ chẩn đoán làm méo mó thực tại

Phản xạ đầu tiên của nhiều lập trình viên khi gặp tình huống này là mở cửa sổ Profiler và bấm ngay nút **Deep Profile**.

Về mặt lý thuyết, Deep Profile sẽ chèn mã theo dõi (instrumentation) vào phần mở đầu (prologue) và kết thúc (epilogue) của mọi method trong toàn bộ các assembly mã nguồn của dự án. Nhờ đó, cây phân cấp trong Profiler Hierarchy sẽ mở rộng chi tiết đến từng hàm con nhỏ nhất mà không cần người lập trình phải can thiệp vào code.

Tuy nhiên, trong các dự án thực tế, Deep Profile lại là một cái bẫy lớn vì các nguyên nhân kỹ thuật cốt lõi:

1. **Hoàn toàn KHÔNG hỗ trợ trên IL2CPP Player Build:** Đây là sự thật kỹ thuật mà các tài liệu cơ bản thường bỏ qua. Deep Profile hoạt động dựa trên cơ chế hook/instrumentation động của Mono JIT runtime. Khi đóng gói game sang môi trường IL2CPP (nền tảng bắt buộc của iOS và chuẩn mực 64-bit của Android), toàn bộ mã nguồn C# được chuyển dịch sang mã nguồn C++ và biên dịch Ahead-Of-Time (AOT). Unity Engine không hỗ trợ Deep Profiling trên các bản build IL2CPP của player.
2. **Méo mó hoàn toàn thời gian thực thi (Timing Distortion):** Chi phí chèn mã theo dõi trên từng phương thức là cố định. Những hàm rất nhỏ chỉ tốn vài nano-giây (như getter/setter, hàm toán học phụ trợ) khi bị bọc instrumentation sẽ bị đội thời gian thực thi lên gấp hàng trăm lần. Kết quả đo lường CPU bị sai lệch hoàn toàn, khiến chúng ta tập trung tối ưu nhầm những hàm vốn dĩ không phải điểm nghẽn thực tế.
3. **Chi phí bộ nhớ khổng lồ (Profiler Buffer Overflow):** Việc ghi lại thông tin của hàng triệu lượt gọi hàm mỗi giây đòi hỏi một lượng RAM cực lớn để lưu trữ trace log. Trên máy tính phát triển, nó làm game giật lag nặng nề; còn khi chạy trên thiết bị di động thật dưới Mono, nó thường làm tràn bộ nhớ và crash văng ứng dụng (Out Of Memory) ngay trước khi kịp vào Scene gameplay cần đo.

Do đó, các studio chuyên nghiệp không sử dụng Deep Profile trên thiết bị thật. Thay vào đó, chúng ta cần một quy trình chẩn đoán nhẹ nhàng hơn, chính xác hơn và có thể chạy mượt mà ngay trên bản build của thiết bị di động.

---

## 2. Quy trình điều tra 3 bước: Allocation Callstacks, ProfilerMarker và Micro-Scoping

Thay vì bắt Profiler theo dõi mọi lời gọi hàm trên đời, tư duy chẩn đoán chuẩn xác là: **Chỉ ghi lại dấu vết tại thời điểm và vị trí phát sinh cấp phát bộ nhớ (GC.Alloc)**.

```mermaid
flowchart LR
    S1["<b>1. Target Device Setup</b><br/>• Build Development trên máy thật<br/>• Bật Allocation Callstacks: GC.Alloc<br/>• Tránh Deep Profile (không hỗ trợ IL2CPP)"]
    S2["<b>2. Truy vết Callstack</b><br/>• Xem Timeline phát hiện khối magenta GC.Alloc<br/>• Sắp xếp Hierarchy theo GC Alloc<br/>• Đọc Call Stacks chỉ đích danh hàm"]
    S3["<b>3. Khoanh vùng Micro-Scope</b><br/>• Dùng ProfilerMarker bọc block nghi vấn<br/>• Chia nhỏ thuật toán phức tạp<br/>• Zero overhead khi xuất bản"]

    S1 -->|"Cắm cáp Profiler"| S2
    S2 -->|"Định vị Method xả rác"| S3
```

Quy trình 3 bước này được triển khai tuần tự như sau:

### Bước 1: Kích hoạt Allocation Callstacks trên thiết bị thật

Trong Unity Profiler (hoặc tại `Project Settings -> Player -> Other Settings -> Profiler Allocation Callstacks`), chúng ta chuyển tùy chọn sang `GC.Alloc` (hoặc `All`).

- Khác với Deep Profile, tính năng **Allocation Callstacks** hoạt động với cơ chế thụ động: Khi mã nguồn chạy bình thường, nó không tốn chi phí chèn mã theo dõi CPU. Chỉ khi nào có một lệnh cấp phát bộ nhớ trên Managed Heap được thực thi, engine mới chụp lại Callstack của luồng đó.
- Đóng gói bản Development Build kèm cờ `Autoconnect Profiler`, cắm cáp kết nối điện thoại với máy tính và chọn thiết bị trong cửa sổ Unity Profiler.

### Bước 2: Đọc trực diện Call Stacks từ sample GC.Alloc

- Chạy qua phân đoạn gameplay nghi vấn. Dừng Profiler tại một frame có lượng `GC Alloc` cao bất thường.
- Quan sát trên Timeline View: các điểm phát sinh cấp phát bộ nhớ sẽ hiển thị dưới dạng các khối màu tím sẫm (magenta) mang nhãn `GC.Alloc`.
- Chuyển sang bảng Hierarchy của Profiler, click vào tiêu đề cột `GC Alloc` để sắp xếp từ cao xuống thấp.
- Mở rộng nhánh con của `Update.ScriptRunBehaviourUpdate` để tìm đến dòng `GC.Alloc` cụ thể.
- Click chọn trực tiếp vào sample `GC.Alloc` đó, rồi nhìn xuống khung **Call Stacks** ở góc dưới cửa sổ Profiler: Unity sẽ hiển thị toàn bộ chuỗi phương thức gọi dẫn tới việc cấp phát bộ nhớ.

 Important

**Lưu ý cấu hình hiển thị dòng code trên thiết bị thật chạy IL2CPP:** Trên Unity Editor hoặc Mono Standalone, Callstack sẽ hiển thị ngay lập tức tên file `.cs` và số dòng code. Tuy nhiên, trên thiết bị di động thật chạy **IL2CPP**, mặc định Callstack chỉ hiển thị tên phương thức (Method Name) mà không có tên file hay số dòng code. Để hiển thị đầy đủ tên file và số dòng code trên thiết bị thật, chúng ta cần vào `Project Settings > Player > Configuration > IL2CPP Stacktrace Information` và chuyển từ `Method Only` sang `Method Name, File Name, and Line Number`. Cần lưu ý rằng tùy chọn này sẽ làm tăng thời gian build và kích thước symbol nhị phân. Ngoài ra, trình tối ưu hóa C++ của IL2CPP có thể inline các hàm phụ trợ nhỏ vào hàm cha, khiến một số hàm trung gian không xuất hiện trên Callstack.

### Bước 3: Khoanh vùng bằng ProfilerMarker khi hàm quá phức tạp

Đôi khi, Callstack chỉ dừng lại ở tên của một phương thức tổng hợp (ví dụ `EnemyManager.TickAI()`) dài cả trăm dòng chứa nhiều vòng lặp. Lúc này, thay vì bật Deep Profile, chúng ta sử dụng kỹ thuật **Micro-Scoping** bằng cách bọc từng khối logic nghi vấn bằng `Unity.Profiling.ProfilerMarker`.

Trong Unity, cấu trúc `ProfilerMarker.Auto()` trả về một `struct ProfilerMarker.AutoScope`. Khi kết hợp với mệnh đề `using (marker.Auto())`, trình biên dịch C# phát ra chỉ thị IL `constrained. callvirt System.IDisposable::Dispose()`, cho phép giải phóng trực tiếp trên stack của CPU mà không gây boxing struct lên Managed Heap. Nhờ đó, chúng ta có thể chia nhỏ hàm để đo lường chính xác mà không tạo ra bất kỳ byte rác nào.

---

## 3. Bốn thủ phạm xả rác ngầm phổ biến nhất trong Update và Cách triệt tiêu

Khi sử dụng Allocation Callstacks, chúng ta sẽ thấy 90% lượng rác ngầm sinh ra trong `Update()` thường rơi vào bốn thủ phạm điển hình sau:

1. **Ghép chuỗi (String Concatenation & Interpolation):** Chuỗi (`string`) trong C# là bất biến (immutable). Các câu lệnh như `"Score: " + score` hay `$"Enemies: {count}"` đều tạo ra các instance chuỗi hoàn toàn mới trên Managed Heap mỗi frame, đồng thời gây boxing các số nguyên đi kèm.
2. **Các API của Unity trả về mảng mới:** Các hàm như `Physics.OverlapSphere`, `Physics.RaycastAll`, `GetComponents<T>()`, hay `Input.touches` đều cấp phát một mảng mới trên heap sau mỗi lần gọi. Thay vào đó, chúng ta bắt buộc phải chuyển sang các biến thể `NonAlloc` (như `Physics.OverlapSphereNonAlloc`) kết hợp với mảng đệm tái sử dụng được cấp phát sẵn.
3. **Lambda Closure capture biến local:** Sử dụng biểu thức lambda trong các hàm tìm kiếm (`List.Find`, `List.RemoveAll`) mà có truy cập vào một biến nằm bên ngoài phạm vi của lambda. Trình biên dịch C# sẽ tự động sinh ra một `DisplayClass` trên Managed Heap mỗi khi hàm đó được gọi.
4. **Boxing Structs:** Ép kiểu từ Value Type sang Reference Type (truyền struct vào `object`, gọi `string.Format`, hoặc truyền struct vào một interface không sử dụng generic constraint `where T : struct`).

### 3.1. Cách tiếp cận tiện tay ban đầu: Bốn cạm bẫy xả rác trong Update

Để minh họa tình huống thực tế, chúng ta hãy xem xét một script quét radar phát hiện mục tiêu thường gặp trong game Action RPG:

```csharp
using System.Collections.Generic;
using UnityEngine;

// Cách tiếp cận tiện tay ban đầu: Tạo rác ngầm liên tục mỗi frame trong vòng lặp Update
public class NaiveRadarScanner : MonoBehaviour
{
    [SerializeField] private float scanRadius = 15f;
    [SerializeField] private int currentTargetHp = 120;
    private readonly List<EnemyTargetData> _enemiesInView = new();

    public string CurrentStatusText { get; private set; }

    private void Update()
    {
        // Cạm bẫy 1: Ghép chuỗi và boxing số nguyên mỗi frame
        CurrentStatusText = "Targets: " + _enemiesInView.Count + " | HP: " + currentTargetHp;

        // Cạm bẫy 2: API Unity trả về mảng mới mỗi frame trên Managed Heap
        // Ví dụ: Physics.OverlapSphere(transform.position, scanRadius) cấp phát Collider[] mới

        // Cạm bẫy 3: Lambda Closure capture biến local 'currentRadius' sinh DisplayClass trên Heap
        float currentRadius = scanRadius;
        var matched = _enemiesInView.Find(enemy => enemy.Distance <= currentRadius);

        // Cạm bẫy 4: Boxing struct khi truyền struct vào tham số nhận object
        LogTelemetry(new EnemyTargetData(1, 10f));
    }

    private void LogTelemetry(object telemetryPayload)
    {
        // Ép kiểu struct EnemyTargetData sang object gây boxing lên Managed Heap
    }
}
```

Nếu một Scene có 50 nhân vật hoặc drone cùng gắn script `NaiveRadarScanner` chạy song song, lượng rác sinh ra từ ghép chuỗi, cấp phát mảng physics và capture lambda sẽ nhanh chóng tích tụ lên hàng chục kilobyte mỗi frame.

### 3.2. Refactor sang Zero-Alloc Architecture & Tích hợp Profiler Scope

Để triệt tiêu hoàn toàn rác bộ nhớ, chúng ta áp dụng các kỹ thuật kiến trúc:

- Dùng `readonly struct` cho dữ liệu mục tiêu để dữ liệu nằm trực tiếp trong mảng liên tục.
- Tái sử dụng mảng đệm (`resultsBuffer`) cho thuật toán quét, trả về số lượng mục tiêu tìm thấy thay vì cấp phát danh sách mới.
- Xây dựng bảng tra cứu chuỗi cho số nguyên từ 0 đến 999 để xóa bỏ hoàn toàn `int.ToString()`.
- Kết hợp với giải pháp TextMeshPro `SetText` để cập nhật giao diện mà không kích hoạt toán tử nối chuỗi `string.Concat`.
- Bóc tách cổng Profiler thông qua interface `IProfilerSampler` theo mẫu thiết kế Null Object Pattern. Nhờ đó, trong runtime Unity chúng ta có thể mở Profiler scope để đo lường, còn trong Unit Test hoặc môi trường headless thì chi phí hoàn toàn bằng không và không phụ thuộc vào native engine ECalls.

Đầu tiên là struct dữ liệu mục tiêu gọn nhẹ:

```csharp
public readonly struct EnemyTargetData
{
    public int Id { get; }
    public float Distance { get; }

    public EnemyTargetData(int id, float distance)
    {
        Id = id;
        Distance = distance;
    }
}
```

Tiếp theo là interface `IProfilerSampler` và các triển khai tương ứng:

```csharp
using System;
using System.Collections.Generic;

public interface IProfilerSampler
{
    IDisposable BeginScope(string markerName);
}

// Triển khai mặc định không tốn chi phí cho Unit Test hoặc bản Release
public class NullProfilerSampler : IProfilerSampler
{
    public static readonly NullProfilerSampler Instance = new NullProfilerSampler();
    private static readonly IDisposable s_EmptyScope = new EmptyDisposable();

    public IDisposable BeginScope(string markerName) => s_EmptyScope;

    private class EmptyDisposable : IDisposable
    {
        public void Dispose() { }
    }
}

// Triển khai giả lập phục vụ kiểm thử tự động xem scope có được mở và đóng chuẩn xác
public class MockProfilerSampler : IProfilerSampler
{
    public List<string> OpenedScopes { get; } = new List<string>();
    public int DisposedCount { get; private set; }

    public IDisposable BeginScope(string markerName)
    {
        OpenedScopes.Add(markerName);
        return new TrackingScope(this);
    }

    private class TrackingScope : IDisposable
    {
        private readonly MockProfilerSampler _owner;
        public TrackingScope(MockProfilerSampler owner) { _owner = owner; }
        public void Dispose() { _owner.DisposedCount++; }
    }
}
```

Để giải quyết vấn đề rác từ hiển thị chuỗi số nguyên trên HUD, bảng tra cứu tĩnh `ZeroAllocIntStringCache` được xây dựng như sau:

```csharp
public static class ZeroAllocIntStringCache
{
    private static readonly string[] s_Cache = new string[1000];

    static ZeroAllocIntStringCache()
    {
        for (int i = 0; i < s_Cache.Length; i++)
        {
            s_Cache[i] = i.ToString();
        }
    }

    public static string GetString(int value)
    {
        if (value >= 0 && value < s_Cache.Length)
        {
            return s_Cache[value];
        }
        return value.ToString();
    }
}
```

 Note

**Lưu ý về hiển thị chuỗi [Zero-Alloc](https://toanlb.dev/posts/theo-duoi-zero-allocation-unity-kim-chi-nam-hay-chiec-bay/) trên UI Unity:** Bảng tra cứu `ZeroAllocIntStringCache` giúp loại bỏ chi phí của `int.ToString()` và boxing số nguyên. Tuy nhiên, nếu trong code vẫn dùng toán tử ghép chuỗi `+` (ví dụ `"Targets: " + ZeroAllocIntStringCache.GetString(count)`), phương thức `string.Concat` của .NET vẫn sẽ cấp phát một chuỗi mới toanh trên Managed Heap mỗi frame. Trong các dự án thực tế trên Unity, giải pháp triệt để là sử dụng API của TextMeshPro: `tmpText.SetText("Targets: {0} | HP: {1}", count, hp)`. Phương thức này nhận tham số nguyên và định dạng trực tiếp vào mảng ký tự `char[]` nội bộ của TextMeshPro mà hoàn toàn không cấp phát chuỗi trung gian nào trên Heap.

Dưới đây là class quét radar đã được tối ưu hóa toàn diện, không cấp phát bất kỳ byte rác nào trên Managed Heap trong vòng lặp game, tích hợp giải pháp lấy chuỗi cache:

```csharp
using System.Collections.Generic;

public class ZeroAllocRadarScanner
{
    private readonly IProfilerSampler _profiler;
    private int _lastTargetCount;

    public int LastTargetCount => _lastTargetCount;

    public ZeroAllocRadarScanner(IProfilerSampler profiler = null)
    {
        _profiler = profiler ?? NullProfilerSampler.Instance;
    }

    // Quét mục tiêu không sinh rác GC: Điền kết quả trực tiếp vào buffer cấp phát sẵn
    public int ScanTargetsNonAlloc(IReadOnlyList<EnemyTargetData> pool, int[] resultsBuffer, float maxRadius)
    {
        if (pool == null || resultsBuffer == null || resultsBuffer.Length == 0)
        {
            return 0;
        }

        using (_profiler.BeginScope("RadarScanner.ScanNonAlloc"))
        {
            int foundCount = 0;
            int bufferCapacity = resultsBuffer.Length;

            for (int i = 0; i < pool.Count; i++)
            {
                var enemy = pool[i];
                if (enemy.Distance <= maxRadius)
                {
                    resultsBuffer[foundCount] = enemy.Id;
                    foundCount++;

                    if (foundCount >= bufferCapacity)
                    {
                        break; // Đã đạt giới hạn mảng đệm, dừng lại an toàn để tránh tràn mảng
                    }
                }
            }

            _lastTargetCount = foundCount;
            return foundCount;
        }
    }

    // Trả về chuỗi số lượng mục tiêu từ mảng cache sẵn, tránh tạo rác int.ToString()
    public string GetCachedTargetCountString()
    {
        return ZeroAllocIntStringCache.GetString(_lastTargetCount);
    }
}
```

### 3.3. Kiểm chứng toàn vẹn logic và đo lường GC Allocation qua Unit Test NUnit

Để chứng minh thuật toán NonAlloc hoạt động ổn định, bảo vệ an toàn biên mảng, quản lý vòng đời Profiler scope và đặc biệt là **đạt chính xác 0 bytes cấp phát bộ nhớ**, bộ kiểm thử tự động `ProfilingArchitectureTests` được thiết lập như sau:

```csharp
using System;
using System.Collections.Generic;
using NUnit.Framework;

[TestFixture]
public class ProfilingArchitectureTests
{
    [Test]
    public void ScanTargetsNonAlloc_WithinRadius_FillsBufferCorrectly()
    {
        var mockProfiler = new MockProfilerSampler();
        var scanner = new ZeroAllocRadarScanner(mockProfiler);
        var enemies = new List<EnemyTargetData>
        {
            new(101, 5f),
            new(102, 12f),
            new(103, 25f), // Nằm ngoài phạm vi bán kính 15f
            new(104, 8f)
        };

        int[] buffer = new int[4];
        int count = scanner.ScanTargetsNonAlloc(enemies, buffer, 15f);

        Assert.AreEqual(3, count);
        Assert.AreEqual(101, buffer[0]);
        Assert.AreEqual(102, buffer[1]);
        Assert.AreEqual(104, buffer[2]);

        // Đảm bảo profiler scope được khởi tạo và giải phóng đúng chu kỳ
        Assert.AreEqual(1, mockProfiler.OpenedScopes.Count);
        Assert.AreEqual("RadarScanner.ScanNonAlloc", mockProfiler.OpenedScopes[0]);
        Assert.AreEqual(1, mockProfiler.DisposedCount);
    }

    [Test]
    public void ScanTargetsNonAlloc_WhenBufferSmallerThanMatches_ClampsToBufferCapacity()
    {
        var scanner = new ZeroAllocRadarScanner();
        var enemies = new List<EnemyTargetData>
        {
            new(1, 2f),
            new(2, 3f),
            new(3, 4f)
        };

        int[] smallBuffer = new int[2]; // Chỉ chứa tối đa 2 phần tử
        int count = scanner.ScanTargetsNonAlloc(enemies, smallBuffer, 10f);

        Assert.AreEqual(2, count);
        Assert.AreEqual(1, smallBuffer[0]);
        Assert.AreEqual(2, smallBuffer[1]);
    }

    [Test]
    public void ScanTargetsNonAlloc_NullOrEmptyInputs_ReturnsZeroSafely()
    {
        var scanner = new ZeroAllocRadarScanner();
        int[] buffer = new int[4];

        Assert.AreEqual(0, scanner.ScanTargetsNonAlloc(null, buffer, 10f));
        Assert.AreEqual(0, scanner.ScanTargetsNonAlloc(new List<EnemyTargetData>(), null, 10f));
    }

    [Test]
    public void ScanTargetsNonAlloc_AllocatesZeroBytesOnManagedHeap()
    {
        var scanner = new ZeroAllocRadarScanner();
        var enemies = new List<EnemyTargetData>
        {
            new(1, 2f),
            new(2, 4f),
            new(3, 8f),
            new(4, 16f)
        };
        int[] buffer = new int[4];

        // Khởi động JIT compiler và nạp phương thức vào bộ nhớ trước khi đo
        scanner.ScanTargetsNonAlloc(enemies, buffer, 10f);

        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        int count = scanner.ScanTargetsNonAlloc(enemies, buffer, 10f);
        long bytesAfter = GC.GetAllocatedBytesForCurrentThread();

        Assert.AreEqual(3, count);
        Assert.AreEqual(0, bytesAfter - bytesBefore, "Thuật toán ScanTargetsNonAlloc phải đạt zero memory allocation trên Managed Heap!");
    }

    [Test]
    public void IntStringCache_WithinRange_ReturnsSamePreallocatedReference()
    {
        var scanner = new ZeroAllocRadarScanner();
        var enemies = new List<EnemyTargetData> { new(1, 2f), new(2, 3f) };
        int[] buffer = new int[2];
        scanner.ScanTargetsNonAlloc(enemies, buffer, 5f);

        string countStr = scanner.GetCachedTargetCountString();
        string directCacheStr = ZeroAllocIntStringCache.GetString(2);

        Assert.AreEqual("2", countStr);
        Assert.AreSame(directCacheStr, countStr, "Chuỗi số từ scanner phải trỏ về cùng một tham chiếu duy nhất trong bảng cache tĩnh.");
    }

    [Test]
    public void IntStringCache_OutOfRange_ReturnsValidFallbackString()
    {
        string result = ZeroAllocIntStringCache.GetString(1500);
        Assert.AreEqual("1500", result);
    }
}
```

---

## 4. Phân tích Đánh đổi Kỹ thuật (Engineering Trade-offs)

Không có kiến trúc nào là hoàn hảo tuyệt đối trong mọi hoàn cảnh. Việc chuyển dịch từ code viết tiện tay ban đầu sang kiến trúc Zero-Alloc đi kèm những chi phí đánh đổi rõ ràng mà đội ngũ kỹ thuật cần cân nhắc:

| Kỹ thuật / Giải pháp | Lợi ích (Ưu điểm) | Chi phí đánh đổi (Trade-offs & Hạn chế) | Khi nào nên áp dụng? |
| --- | --- | --- | --- |
| **Mảng đệm cấp phát sẵn (`resultsBuffer`)** | Triệt tiêu 100% rác bộ nhớ mỗi frame; dữ liệu nằm liên tục trong RAM, thân thiện với CPU Cache. | Bị giới hạn dung lượng cố định (`capacity`), nếu mục tiêu vượt quá buffer sẽ bị bỏ sót; tốn một lượng RAM tĩnh cố định. | Bắt buộc trong các vòng lặp tần suất cao (`Update`, `FixedUpdate`) cho AI, Radar, Vật lý. |
| **Bảng tra cứu số nguyên tĩnh (`ZeroAllocIntStringCache`)** | Loại bỏ hoàn toàn boxing và `int.ToString()`; tra cứu O(1) từ mảng tĩnh tạo sẵn. | Chỉ hỗ trợ dải giá trị hữu hạn (0-999); vẫn sinh rác nếu tiếp tục dùng phép cộng chuỗi `+` thay vì `TextMeshPro.SetText()`. | Dùng cho HUD, bảng điểm, số lượng đạn, thanh máu hiển thị liên tục mỗi frame. |
| **Profiler Scope Abstraction (`IProfilerSampler`)** | Cho phép chạy Unit Test tự động trên CI/CD mà không bị lỗi crash native ECall `SecurityException`. | Tốn thêm một tầng gọi hàm gián tiếp qua interface (virtual dispatch); trong code production thuần Unity nên dùng trực tiếp `ProfilerMarker.Auto()`. | Phù hợp với các hệ thống Core, Framework cần kiểm thử tự động tách biệt khỏi Engine. |
| **Allocation Callstacks** | Rất nhẹ, chỉ chụp callstack khi có cấp phát trên Heap; không làm méo mó thời gian CPU; chạy tốt trên máy thật. | Không đo lường thời gian thực thi của các thuật toán thuần túy tính toán CPU; trên IL2CPP cần bật cờ symbol để thấy số dòng code. | Bước đầu tiên khi phát hiện `GC.Alloc` trong vòng lặp game để định vị thủ phạm. |

---

## 5. Phân biệt CPU Profiler và Memory Profiler Package

Trong quá trình tối ưu hóa bộ nhớ, nhiều lập trình viên thường băn khoăn: Khi nào thì dùng Unity CPU Profiler (Allocation Callstacks), và khi nào thì cần đến **Memory Profiler Package**?

Hai công cụ này giải quyết hai bài toán hoàn toàn khác biệt:

| Tiêu chí so sánh | Unity CPU Profiler (Allocation Callstacks) | Unity Memory Profiler Package |
| --- | --- | --- |
| **Mục tiêu chẩn đoán** | Cấp phát bộ nhớ ngắn hạn phát sinh theo từng frame | Cấp phát bộ nhớ dài hạn, rò rỉ bộ nhớ qua các Scene |
| **Bản chất dữ liệu** | Đo lường lưu lượng rác xả ra trong `Update()`, `FixedUpdate()` | Chụp ảnh Snapshot toàn bộ trạng thái Managed và Native Memory |
| **Cách thức phân tích** | Dò theo Callstack để tìm hàm gọi `new` hoặc gây boxing | So sánh Snapshot 1 vs Snapshot 2 (Diff) để tìm object còn kẹt lại |
| **Trường hợp sử dụng** | Khắc phục hiện tượng giật khựng chu kỳ (GC Spikes) | Khắc phục hiện tượng chơi lâu bị văng game (Out Of Memory) |
| **Chi phí đo đạc** | Nhẹ, có thể chạy liên tục theo thời gian thực | Nặng, chỉ chụp tại các thời điểm rời rạc (chuyển Scene, đóng UI) |

Nếu game của chúng ta đang chạy mượt mà tự nhiên bị khựng một nhịp rồi mượt lại ngay, thủ phạm nằm ở rác ngắn hạn trong vòng lặp game: hãy dùng **Allocation Callstacks**.

Nếu game càng chơi lâu càng tốn RAM, sau khi thoát màn chơi quay về sảnh chính mà RAM không giảm rồi cuối cùng bị hệ điều hành tắt ứng dụng, thủ phạm nằm ở việc rò rỉ tham chiếu tĩnh: hãy dùng **Memory Profiler Package**.

---

## 6. Đúc kết thực tế

Tối ưu hóa bộ nhớ trong Unity không phải là việc ngồi đoán mò hay đọc code chay giữa hàng trăm script. Đó là một quy trình kỹ thuật có phương pháp luận rõ ràng:

- Tuyệt đối tránh lạm dụng Deep Profile trên thiết bị thật vì engine không hỗ trợ trên IL2CPP và overhead của nó sẽ làm sai lệch hoàn toàn dữ liệu đo đạc.
- Hãy tận dụng sức mạnh của **Allocation Callstacks** kết hợp bản Development Build trên máy thật: bật tùy chọn `IL2CPP Stacktrace Information` để chỉ thẳng số dòng code đang cấp phát bộ nhớ.
- Khi cần bóc tách một hàm dài, hãy sử dụng **ProfilerMarker** để khoanh vùng từng block nhỏ mà không làm ảnh hưởng tới toàn bộ dự án.
- Thiết kế code trong vòng lặp `Update` theo triết lý Zero-Alloc: tái sử dụng mảng đệm, tránh capture lambda, và kết hợp `ZeroAllocIntStringCache` với `TextMeshPro.SetText()`.

Trong các dự án game hiện tại, phương pháp nào đang được đội ngũ kỹ thuật áp dụng để kiểm soát rác bộ nhớ trong các vòng lặp tần suất cao? Đâu là những thách thức thường gặp nhất khi cấu hình Allocation Callstacks trên các thiết bị di động cấu hình thấp?
