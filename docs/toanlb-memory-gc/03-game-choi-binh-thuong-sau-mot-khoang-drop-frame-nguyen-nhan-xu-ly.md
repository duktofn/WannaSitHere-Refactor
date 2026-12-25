---
title: "Game đang 60 FPS tự nhiên giật khựng rồi mượt lại: Bản chất chu kỳ GC Spike và quy trình chẩn đoán chuẩn xác"
url: https://toanlb.dev/posts/game-choi-binh-thuong-sau-mot-khoang-drop-frame-nguyen-nhan-xu-ly/
date: 2026-10-23
reading_time: "~20 phút đọc"
tags: [memory-garbage-collection]
---

# Game đang 60 FPS tự nhiên giật khựng rồi mượt lại: Bản chất chu kỳ GC Spike và quy trình chẩn đoán chuẩn xác

> Nguồn: https://toanlb.dev/posts/game-choi-binh-thuong-sau-mot-khoang-drop-frame-nguyen-nhan-xu-ly/  
> Ngày đăng: 23 Oct, 2026 • ~20 phút đọc

Trong quá trình phát triển game di động, đặc biệt là các thể loại đòi hỏi nhịp độ phản xạ cao như bắn súng góc nhìn trên xuống, chặt chém, hay chạy vô tận, có một tình huống suy giảm hiệu năng rất đặc trưng mà hầu như lập trình viên nào cũng từng đối mặt:

Khi mở game lên trải nghiệm, màn hình hiển thị 60 FPS cực kỳ mượt mà, các chuyển động nhân vật và thao tác vuốt chạm phản hồi ngay tức thì. Tuy nhiên, cứ chạy được khoảng 3 đến 5 giây, màn hình lại bị khựng một nhịp rõ rệt (frame time đột ngột nhảy vọt từ 16.6ms lên 70ms - 100ms), sau đó lại trơn tru trở lại như chưa từng có chuyện gì xảy ra.

Hiện tượng khựng hình lặp đi lặp lại theo chu kỳ đều đặn này khiến trải nghiệm người chơi bị đứt gãy. Khi chưa nắm vững luồng thực thi bên dưới của engine, nhiều anh em thường vội vàng đoán mò nguyên nhân: nghi ngờ đồ họa 3D quá nặng nên vội hạ độ phân giải texture, giảm số lượng đa giác của 3D model, hay tắt đổ bóng. Dù vậy, sau khi làm đủ mọi cách tinh giản đồ họa, nhịp giật chu kỳ đó vẫn xuất hiện chính xác từng giây.

Để giải quyết dứt điểm vấn đề, chúng ta cần hiểu rõ quy trình chẩn đoán qua công cụ đo lường và bản chất cơ chế quản lý bộ nhớ bên dưới của Unity.

Nếu đang điều tra một frame bị khựng, [cẩm nang quản lý bộ nhớ Unity](https://toanlb.dev/tags/memory-garbage-collection/) giúp chọn bước đo phù hợp với triệu chứng trên Profiler.

---

## Quy trình chẩn đoán: Tại sao không bao giờ Profile trên Unity Editor?

Sai lầm phổ biến nhất khi chẩn đoán hiệu năng là bấm nút Play Mode ngay trên Unity Editor rồi mở cửa sổ Profiler lên quan sát.

Unity Editor chứa một khối lượng khổng lồ các tác vụ ngầm không hề tồn tại trong bản game chính thức:

1. Giao diện Editor được vẽ liên tục bằng IMGUI hoặc UI Toolkit, chiếm dụng đáng kể CPU trên [Main Thread](https://toanlb.dev/posts/tai-sao-ads-sdk-bat-buoc-chay-tren-main-thread/).
2. Cửa sổ Scene View, Inspector và Console liên tục nhận dữ liệu phản chiếu (reflection) và ghi log.
3. Bộ gom rác của Mono Runtime trên Editor hoạt động trên một vùng nhớ riêng với các ngưỡng cấp phát hoàn toàn khác biệt so với môi trường chạy IL2CPP trên thiết bị thật.

Việc đo đạc trực tiếp trên Editor sẽ cung cấp những số liệu sai lệch, khiến chúng ta tốn thời gian tối ưu những đoạn code vốn dĩ không phải là điểm nghẽn trong bản build thực tế.

```mermaid
flowchart LR
    A["1. Đóng gói Development Build<br/>(Bật Autoconnect & GC Callstacks)"] --> B["2. Cắm cáp Target Device<br/>(Chạy Profiler trên thiết bị thật)"]
    B --> C["3. Chuyển Timeline View<br/>(Định vị Marker GC.Collect)"]
    C --> D["4. Bật Allocation Callstacks<br/>(Truy vết hàm xả rác trong Update)"]
```

Quy trình chẩn đoán tiêu chuẩn trên dự án thực tế bao gồm các bước sau:

1. **Đóng gói Development Build:** Trong cửa sổ Build Settings, tích chọn mục `Development Build`, `Autoconnect Profiler` và `Deep Profiling Support` (hoặc ưu tiên chỉ bật riêng `Enable Allocation Callstacks` trong Player Settings để tránh làm biến dạng frame rate do overhead của Deep Profile).
2. **Kết nối trực tiếp thiết bị thật (Target Device):** Cắm cáp kết nối điện thoại hoặc thiết bị thử nghiệm với máy tính, mở Unity Profiler và chọn thiết bị làm nguồn ghi dữ liệu.
3. **Đọc Timeline View thay vì Hierarchy View:** Bảng Hierarchy chỉ hiển thị thời gian trung bình của các hàm, làm mờ đi các đỉnh đột biến (spikes). Khi quan sát thấy frame bị giật kéo dài trên biểu đồ CPU Usage, hãy chuyển sang chế độ xem Timeline để thấy thứ tự thực thi tuần tự của Main Thread.
4. **Nhận diện Marker gây tắc nghẽn:**
  - Nếu xuất hiện marker `GC.Collect` hoặc `GarbageCollector.CollectIncremental`, 95% nguyên nhân dẫn tới hiện tượng giật chu kỳ là do hiện tượng rác bộ nhớ đầy và kích hoạt thu gom rác.
  - Nếu xuất hiện marker `Resources.Load`, `AssetBundle.LoadAsset` hoặc `Instantiate`, nguyên nhân là do đọc dữ liệu từ ổ đĩa hoặc nhân bản Prefab nặng đồng bộ ngay giữa gameplay.
  - Nếu xuất hiện marker `Physics.Simulate`, nguyên nhân đến từ đột biến tính toán va chạm vật lý hoặc số vòng lặp `FixedUpdate` bị dồn toa.

---

## Bản chất cơ chế GC Spike: Tại sao lại giật theo chu kỳ đều đặn?

Trong Unity, mã nguồn C# được quản lý bộ nhớ tự động thông qua bộ gom rác [Boehm GC](https://toanlb.dev/posts/tai-sao-gc-da-thu-gom-nhung-ram-khong-giam-heap-fragmentation/) (Boehm-Demers-Weiser Collector trên cả Mono lẫn IL2CPP).

Khi chúng ta khai báo và khởi tạo các đối tượng kiểu tham chiếu (reference types như `class`, mảng, chuỗi `string`, closure trong lambda) bên trong hàm `Update()`, các vùng nhớ này được cấp phát trực tiếp trên managed heap.

Khác với các bộ gom rác có dồn mảnh (Compacting GC) như .NET CLR chuẩn vốn sử dụng con trỏ tịnh tiến tuyến tính (bump pointer), Boehm GC của Unity là bộ gom rác **hoàn toàn không dồn mảnh (Non-compacting, non-moving)** để đảm bảo an toàn tuyệt đối cho các con trỏ bộ nhớ gốc của engine C++. Nó quản lý bộ nhớ thông qua các danh sách khối trống phân tầng theo kích thước (Segregated Free Lists). Trong những giây đầu tiên, việc tìm kiếm ô nhớ trống trong Free List diễn ra rất nhanh nên game vẫn duy trì trọn vẹn 60 FPS (tương đương 16.6ms cho mỗi frame).

Tuy nhiên, lượng rác này không tự biến mất mà liên tục tích tụ vào managed heap:

```mermaid
flowchart LR
    Step1["Frame 1 - 240: 60 FPS<br/>(Xả rác 25KB / frame liên tục)"] --> Step2["Managed Heap chạm trần<br/>(Hết ô trống trong Free List)"]
    Step2 --> Step3["GC Stop-The-World<br/>(Khóa Main Thread 80ms)"]
    Step3 --> Step4["Reset danh sách Free List<br/>(Game mượt lại 3-5 giây)"]
```

Giả sử trong một tựa game hành động 60 FPS, vòng lặp `Update()` của chúng ta vô tình sinh ra 25KB rác mỗi frame:

- Mỗi giây trôi qua: 60×25 KB=1.5 MB60 \times 25\text{ KB} = 1.5\text{ MB}60×25 KB=1.5 MB rác đổ vào bộ nhớ.
- Sau khoảng 4 giây: Lượng rác tạm thời tích tụ lên tới 6MB.

Mặc dù trên các phiên bản Unity hiện đại (Unity 2021 LTS và Unity 6), tính năng [Incremental GC](https://toanlb.dev/posts/incremental-gc-unity-co-that-su-giai-quyet-triet-de-giat-lag/) đã được kích hoạt mặc định nhằm chia nhỏ việc đánh dấu rác thành từng lát cắt (~3ms mỗi frame), nhưng Incremental GC không phải là giải pháp vạn năng. Khi tốc độ sinh rác trong `Update()` quá ồ ạt vượt quá năng lực dọn dẹp của lát cắt 3ms, hoặc khi các ô nhớ trong Free List bị phân mảnh nặng nề buộc engine phải giãn nở heap (Heap Expansion xin thêm RAM từ hệ điều hành), Boehm GC **buộc phải hủy bỏ chế độ lát cắt và kích hoạt một đợt Full GC Stop-The-World khẩn cấp**:

1. Toàn bộ hoạt động thực thi trên Main Thread bị đình chỉ hoàn toàn để đảm bảo đồ thị đối tượng không bị thay đổi trong lúc quét.
2. GC duyệt qua toàn bộ các điểm neo gốc (GC Roots) bao gồm các biến static, ngăn xếp các luồng (thread stacks), thanh ghi CPU và bảng giữ tham chiếu mạnh từ tầng Native C++ (Strong GCHandles giữ các đối tượng Scene còn sống).
3. Quá trình đánh dấu (Mark) các đối tượng còn sống và dọn sạch (Sweep) các vùng nhớ chết tốn từ 60ms đến 120ms tùy thuộc vào số lượng đối tượng đang tồn tại trên heap.

Khoảng thời gian khóa cứng 80ms này khiến frame hiện tại bị kéo dài gấp 5 lần ngân sách tiêu chuẩn 16.6ms. Người chơi sẽ nhìn thấy game bị khựng đứng một nhịp. Ngay sau khi dọn rác xong, Main Thread tiếp tục hoạt động, FPS lập tức quay về 60 FPS mượt mà cho đến khi thùng rác đầy trở lại sau 4 giây tiếp theo, tạo thành một chu kỳ giật lag tuần hoàn hoàn hảo.

---

## 4 nguồn sinh rác ngầm phổ biến nhất trong vòng lặp Game Loop

Để triệt tiêu hiện tượng giật chu kỳ, mục tiêu bắt buộc trong quá trình tối ưu vòng lặp game (`Update`, `LateUpdate`, `FixedUpdate`) là đưa lượng cấp phát rác về con số lý tưởng: **0 bytes / frame**.

Dưới đây là 4 thói quen tiện tay ban đầu tạo ra lượng rác khổng lồ mà nhiều lập trình viên thường không để ý:

### 1. Nối chuỗi và nội suy chuỗi để hiển thị thông tin UI

Chuỗi `string` trong C# là kiểu dữ liệu bất biến (immutable). Mỗi khi thực hiện phép nối chuỗi hoặc nội suy chuỗi `$"{score}"`, một đối tượng chuỗi mới toanh buộc phải được cấp phát trên managed heap:

```csharp
public class StringConcatenationSnippet : MonoBehaviour
{
    public string displayedHealthText;
    private int _currentHealth = 100;
    private int _maxHealth = 100;

    // Gay rac lien tuc moi frame: Cap phat 3 den 4 doi tuong chuoi moi tren heap
    private void Update()
    {
        displayedHealthText = "HP: " + _currentHealth + " / " + _maxHealth;
    }
}
```

### 2. Hiện tượng Boxing khi gọi hàm nhận object hoặc Enum

Khi truyền một giá trị kiểu cấu trúc (struct hoặc enum) vào một hàm nhận tham số kiểu `object` hoặc `System.Enum`, C# CLR buộc phải bọc giá trị đó vào một hộp tham chiếu trên managed heap:

```csharp
[System.Flags]
public enum CharacterCombatState
{
    None = 0,
    Stunned = 1 << 0,
    Poisoned = 1 << 1,
    Invulnerable = 1 << 2
}

public static class EnumBoxingSnippet
{
    // HasFlag nhan System.Enum (kieu tham chieu object) gay Boxing tren heap
    public static bool CheckStatus(CharacterCombatState state, CharacterCombatState flag)
    {
        return state.HasFlag(flag);
    }

    // Cach toi uu khong gay Boxing: Su dung toan tu bitwise truc tiep
    public static bool CheckStatusOptimized(CharacterCombatState state, CharacterCombatState flag)
    {
        return (state & flag) == flag;
    }
}
```

### 3. Gọi các hàm Unity API trả về mảng mới mỗi lần thực thi

Nhiều hàm tích hợp sẵn của Unity có thói quen cấp phát một mảng mới trên managed heap mỗi khi được gọi thay vì ghi đè vào mảng có sẵn:

- `Physics.RaycastAll(...)` hoặc `Physics.OverlapSphere(...)`: Cấp phát một mảng `RaycastHit[]` hoặc `Collider[]` mới tinh.
- `GetComponents<T>()`: Cấp phát mảng thành phần mới nếu không truyền vào một danh sách `List<T>`.
- `mesh.vertices` hoặc `mesh.triangles`: Sao chép toàn bộ dữ liệu từ Native C++ sang một mảng C# mới trên managed heap.

### 4. Sử dụng LINQ và Lambda Closure trong Update

LINQ được thiết kế cho các tác vụ xử lý dữ liệu nơi sự tiện lợi được ưu tiên hơn chi phí cấp phát bộ nhớ. Khi dùng `.Where()`, `.OrderBy()` hay `.FirstOrDefault()` trong vòng lặp game, mỗi toán tử LINQ sẽ khởi tạo các đối tượng `IEnumerator` và iterator trên heap. Đồng thời, nếu hàm lambda sử dụng lại một biến cục bộ bên ngoài, trình biên dịch C# sẽ tự động sinh một class ẩn (display class) trên managed heap để bắt giữ biến đó.

---

## Code thực tế: Hệ thống quét mục tiêu chiến đấu

Hãy đặt vào một ngữ cảnh cụ thể: Một tựa game hành động góc nhìn trên xuống (Top-down Shooter). Nhân vật chính sở hữu một radar chiến đấu cần liên tục quét tìm quái vật gần nhất trong phạm vi 15 mét ở mỗi frame, sau đó tính toán khoảng cách và cập nhật tên mục tiêu cùng lượng máu lên thanh HUD. Ràng buộc kỹ thuật của dự án là phải giữ vững 60 FPS cố định trên các dòng máy di động tầm trung và ngân sách sinh rác của hệ thống radar trong hàm `Update()` phải đạt mức 0 bytes.

### Cách tiếp cận ban đầu: Tiện tay nhưng xả rác theo chu kỳ

Trong phiên bản viết nhanh ban đầu, việc quét mục tiêu và cập nhật giao diện thường được giải quyết bằng các hàm tiện ích có sẵn kết hợp LINQ:

```csharp
using System.Linq;
using UnityEngine;

public class NaiveCombatRadar : MonoBehaviour
{
    [SerializeField] private float _scanRadius = 15f;
    [SerializeField] private LayerMask _enemyLayer;

    // Chuoi hien thi tren HUD (hoac Text / TMP_Text tren Inspector)
    public string displayedTargetText;

    private void Update()
    {
        // 1. OverlapSphere cap phat 1 mang Collider[] moi tren managed heap moi frame
        Collider[] hits = Physics.OverlapSphere(transform.position, _scanRadius, _enemyLayer);

        if (hits != null && hits.Length > 0)
        {
            Vector3 currentPos = transform.position;

            // 2. LINQ OrderBy va lambda closure tao cac iterator va delegate tren heap
            Collider nearestEnemy = hits
                .OrderBy(c => Vector3.Distance(currentPos, c.transform.position))
                .FirstOrDefault();

            if (nearestEnemy != null)
            {
                float distance = Vector3.Distance(currentPos, nearestEnemy.transform.position);

                // 3. Noi chuoi format lien tuc moi frame tao rac chuoi khong lo
                displayedTargetText = "Muc tieu: " + nearestEnemy.name + " (" + distance.ToString("F1") + "m)";
            }
        }
        else
        {
            displayedTargetText = "Khong co muc tieu";
        }
    }
}
```

Ở đoạn code trên, mỗi frame chạy qua sinh ra ít nhất 3 lần cấp phát trên managed heap:

1. Mảng `Collider[]` từ `Physics.OverlapSphere`.
2. Đối tượng delegate và iterator từ chuỗi LINQ `OrderBy`.
3. Chuỗi string mới tạo ra từ phép cộng chuỗi gán vào `_targetHudText.text`.

Ở tốc độ 60 FPS, chỉ riêng một component radar này đã xả ra hàng chục kilobyte rác mỗi giây, trực tiếp gây ra hiện tượng khựng hình sau mỗi vài giây chơi game.

---

### Giải pháp tối ưu: Triệt tiêu hoàn toàn rác trong vòng lặp game

Để đưa lượng cấp phát về 0 bytes, chúng ta áp dụng 3 kỹ thuật cốt lõi:

1. Dùng `Physics.OverlapSphereNonAlloc` kết hợp mảng đệm cố định (`pre-allocated buffer`).
2. Thay thế toàn bộ LINQ bằng vòng lặp truyền thống và so sánh bình phương khoảng cách (`sqrMagnitude`) để tránh phép tính căn bậc hai `Mathf.Sqrt`.
3. Áp dụng kỹ thuật kiểm tra biến động dữ liệu (Dirty-check / Value Cache) cho UI: Chỉ định dạng chuỗi khi ID mục tiêu thay đổi hoặc khoảng cách biến thiên vượt qua một ngưỡng dung sai nhất định.

Để phục vụ việc kiểm thử logic tự động mà không bị phụ thuộc vào môi trường Unity Scene, mình tách riêng logic tìm kiếm mục tiêu thành một class C# thuần đặt tên là `TargetScanResolver`:

```csharp
using System;
using UnityEngine;

// Struct đại diện ứng viên mục tiêu quét được, độc lập với GameObject để hỗ trợ kiểm thử
public readonly struct TargetCandidate
{
    public readonly int Id;
    public readonly string Name;
    public readonly Vector3 Position;

    public TargetCandidate(int id, string name, Vector3 position)
    {
        Id = id;
        Name = name;
        Position = position;
    }
}

// Struct chua ket qua tim kiem muc tieu, hoan toan 0 bytes GC Alloc
public readonly struct TargetScanResult : IEquatable<TargetScanResult>
{
    public readonly int TargetId;
    public readonly float Distance;
    public readonly bool HasTarget;

    public TargetScanResult(int targetId, float distance, bool hasTarget)
    {
        TargetId = targetId;
        Distance = distance;
        HasTarget = hasTarget;
    }

    public bool Equals(TargetScanResult other)
    {
        return TargetId == other.TargetId &&
               HasTarget == other.HasTarget &&
               Math.Abs(Distance - other.Distance) < 0.01f;
    }

    public override bool Equals(object obj) => obj is TargetScanResult other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = TargetId.GetHashCode();
            hash = (hash * 397) ^ HasTarget.GetHashCode();
            return hash;
        }
    }

    public static bool operator ==(TargetScanResult left, TargetScanResult right) => left.Equals(right);
    public static bool operator !=(TargetScanResult left, TargetScanResult right) => !left.Equals(right);
}

// Class logic thuan C# xu ly tim kiem tren bo dem co san
public static class TargetScanResolver
{
    // Ham xu ly danh cho ung vien thuan C# (phuc vu Unit Test va logic bóc tách)
    public static TargetScanResult FindNearestTarget(
        Vector3 origin,
        TargetCandidate[] buffer,
        int count)
    {
        if (count <= 0 || buffer == null)
        {
            return new TargetScanResult(-1, 0f, false);
        }

        int bestIndex = -1;
        float minSqrDistance = float.MaxValue;

        for (int i = 0; i < count; i++)
        {
            Vector3 diff = buffer[i].Position - origin;
            float sqrDist = diff.sqrMagnitude; // Tranh tinh can bac hai ton CPU

            if (sqrDist < minSqrDistance)
            {
                minSqrDistance = sqrDist;
                bestIndex = i;
            }
        }

        if (bestIndex < 0)
        {
            return new TargetScanResult(-1, 0f, false);
        }

        float actualDistance = Mathf.Sqrt(minSqrDistance);
        TargetCandidate best = buffer[bestIndex];
        return new TargetScanResult(best.Id, actualDistance, true);
    }

    // Overload cho mang Collider[] cua Unity Physics trong gameplay (hoan toan 0 bytes GC Alloc)
    public static TargetScanResult FindNearestTarget(
        Vector3 origin,
        Collider[] buffer,
        int hitCount,
        out Collider bestCollider)
    {
        bestCollider = null;

        if (hitCount <= 0 || buffer == null)
        {
            return new TargetScanResult(-1, 0f, false);
        }

        float minSqrDistance = float.MaxValue;

        for (int i = 0; i < hitCount; i++)
        {
            Collider col = buffer[i];
            if (col == null) continue;

            Vector3 diff = col.transform.position - origin;
            float sqrDist = diff.sqrMagnitude;

            if (sqrDist < minSqrDistance)
            {
                minSqrDistance = sqrDist;
                bestCollider = col;
            }
        }

        if (bestCollider == null)
        {
            return new TargetScanResult(-1, 0f, false);
        }

        float actualDistance = Mathf.Sqrt(minSqrDistance);
        int targetId = bestCollider.gameObject.GetInstanceID();

        // Luu y ky thuat: Tuyet doi KHONG goi bestCollider.name o day vi se sinh rac string moi frame!
        return new TargetScanResult(targetId, actualDistance, true);
    }
}
```

Tiếp theo là component MonoBehaviour gắn trong game. Toàn bộ mảng đệm được tiền cấp phát trong hàm `Awake`, và việc cập nhật Text chỉ diễn ra khi dữ liệu có biến động thực sự:

```csharp
using UnityEngine;

// Interface bóc tách việc hiển thị, giúp code độc lập với UGUI Text, TextMeshPro hay UI Toolkit
public interface ITargetHudView
{
    void SetTargetText(string text);
}

// Presenter chịu trách nhiệm dirty-check và định dạng chuỗi hiển thị
public class RadarHudPresenter
{
    private readonly ITargetHudView _view;
    private TargetScanResult _lastResult;
    private string _cachedTargetName = string.Empty;

    public int FormatCount { get; private set; }
    public int CurrentTargetId => _lastResult.TargetId;

    public RadarHudPresenter(ITargetHudView view)
    {
        _view = view;
        _lastResult = new TargetScanResult(-1, 0f, false);
    }

    private bool ShouldUpdateView(TargetScanResult current, TargetScanResult last)
    {
        if (current.TargetId != last.TargetId || current.HasTarget != last.HasTarget)
        {
            return true;
        }

        // Do lech khoang cach vuot qua nguong dung sai 0.1m moi can format chuoi Text
        return Math.Abs(current.Distance - last.Distance) >= 0.1f;
    }

    public void OnScanResult(TargetScanResult result, string newTargetName = null)
    {
        // Dirty-check: Chi xu ly khi muc tieu doi hoac khoang cach lech tren 0.1m
        if (ShouldUpdateView(result, _lastResult))
        {
            // Neu muc tieu thay doi ID, cap nhat lai ten moi (chi doc name 1 lan duy nhat!)
            if (result.TargetId != _lastResult.TargetId)
            {
                _cachedTargetName = newTargetName ?? string.Empty;
            }

            _lastResult = result;
            FormatCount++;

            if (_view == null) return;

            if (result.HasTarget)
            {
                _view.SetTargetText($"Muc tieu: {_cachedTargetName} ({result.Distance:F1}m)");
            }
            else
            {
                _view.SetTargetText("Khong co muc tieu");
            }
        }
    }
}

public class ZeroAllocCombatRadar : MonoBehaviour
{
    [SerializeField] private float _scanRadius = 15f;
    [SerializeField] private LayerMask _enemyLayer;

    private RadarHudPresenter _presenter;

    // Bo dem tinh co dinh duoc khoi tao truoc, khong cap phat trong Update
    private readonly Collider[] _hitBuffer = new Collider[32];

    public void Initialize(ITargetHudView hudView)
    {
        _presenter = new RadarHudPresenter(hudView);
    }

    private void Awake()
    {
        if (_presenter == null)
        {
            _presenter = new RadarHudPresenter(null);
        }
    }

    public void TickScan(Vector3 currentPos)
    {
        // NonAlloc ghi de truc tiep vao mang _hitBuffer co san -> 0 bytes GC Alloc
        int hitCount = Physics.OverlapSphereNonAlloc(
            currentPos,
            _scanRadius,
            _hitBuffer,
            _enemyLayer
        );

        Collider bestCollider;
        TargetScanResult currentResult = TargetScanResolver.FindNearestTarget(
            currentPos,
            _hitBuffer,
            hitCount,
            out bestCollider
        );

        // Chi truy cap bestCollider.name khi muc tieu thay doi ID -> Loai bo hoan toan rac string moi frame!
        string newName = null;
        if (currentResult.HasTarget && currentResult.TargetId != _presenter.CurrentTargetId && bestCollider != null)
        {
            newName = bestCollider.name;
        }

        _presenter?.OnScanResult(currentResult, newName);
    }

    private void Update()
    {
        TickScan(transform.position);
    }

    private void OnDisable()
    {
        // Don sach mang dem de tranh ro ri tham chieu Managed Shell khi component khong hoat dong
        System.Array.Clear(_hitBuffer, 0, _hitBuffer.Length);
    }
}
```

Bên cạnh việc triệt tiêu rác trong vòng lặp chính, chúng ta cũng cần một chiến lược dọn rác chủ động (Proactive GC Orchestration) cho các thời điểm an toàn. Mình tự viết một class mang tên `GCOrchestrator` để gom các đợt quét rác vào lúc chuyển Scene, màn hình nạp hoặc khi game tạm dừng:

```csharp
using System;
using UnityEngine;
using UnityEngine.Scripting;

public static class GCOrchestrator
{
    private static DateTime _lastCollectTime = DateTime.MinValue;
    private static readonly TimeSpan MinCollectInterval = TimeSpan.FromSeconds(15);

    // Goi tai cac Safe Windows (man hinh Loading, ket thuc tran, mo Popup Menu)
    public static bool TriggerSafeGarbageCollection(bool force = false)
    {
        DateTime now = DateTime.UtcNow;

        if (!force && (now - _lastCollectTime) < MinCollectInterval)
        {
            return false;
        }

        _lastCollectTime = now;

        // Thu gom sach se managed heap trong thoi gian an toan
        GC.Collect();

        // Luu y thuc te: O cac man hinh Loading lon, nen ket hop goi them:
        // Resources.UnloadUnusedAssets(); de giai phong ca vung nho Native rác
        return true;
    }

    // Ho tro Fast Enter Play Mode (Disable Domain Reload) trong Unity 6 & 2022 LTS
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    public static void ResetCollectTimerForTesting()
    {
        _lastCollectTime = DateTime.MinValue;
    }
}
```

---

### Bộ kiểm thử tự động với NUnit

Để đảm bảo thuật toán lọc mục tiêu hoạt động chính xác trong mọi tình huống (khi không có mục tiêu, khi có nhiều mục tiêu ở các khoảng cách khác nhau) và cơ chế dọn rác an toàn hoạt động đúng hạn mức thời gian, chúng ta thiết lập bộ Unit Test độc lập:

```csharp
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public class ZeroAllocRadarTests
{
    private class FakeTargetHudView : ITargetHudView
    {
        public string LastText { get; private set; }
        public int CallCount { get; private set; }

        public void SetTargetText(string text)
        {
            LastText = text;
            CallCount++;
        }
    }

    [SetUp]
    public void SetUp()
    {
        GCOrchestrator.ResetCollectTimerForTesting();
    }

    [Test]
    public void FindNearestTarget_WithMultipleCandidates_ReturnsClosest()
    {
        Vector3 playerPos = Vector3.zero;
        var candidates = new TargetCandidate[]
        {
            new TargetCandidate(1, "Enemy_A", new Vector3(5f, 0f, 0f)),
            new TargetCandidate(2, "Enemy_B", new Vector3(2f, 0f, 0f)),
            new TargetCandidate(3, "Enemy_C", new Vector3(10f, 0f, 0f))
        };

        TargetScanResult result = TargetScanResolver.FindNearestTarget(playerPos, candidates, 3);

        Assert.IsTrue(result.HasTarget);
        Assert.AreEqual(2, result.TargetId);
        Assert.AreEqual(2.0f, result.Distance, 0.01f);
    }

    [Test]
    public void FindNearestTarget_EmptyBuffer_ReturnsNoTarget()
    {
        Vector3 playerPos = Vector3.zero;
        var candidates = new TargetCandidate[8];

        TargetScanResult result = TargetScanResolver.FindNearestTarget(playerPos, candidates, 0);

        Assert.IsFalse(result.HasTarget);
        Assert.AreEqual(-1, result.TargetId);
    }

    [Test]
    public void TargetScanResult_Equals_ReturnsTrueForSameValues()
    {
        var result1 = new TargetScanResult(101, 5.0f, true);
        var result2 = new TargetScanResult(101, 5.0f, true);

        Assert.IsTrue(result1.Equals(result2));
        Assert.IsTrue(result1 == result2);
        Assert.AreEqual(result1.GetHashCode(), result2.GetHashCode());
    }

    [Test]
    public void TargetScanResult_Equals_ReturnsFalseWhenTargetChanges()
    {
        var result1 = new TargetScanResult(101, 5.0f, true);
        var result2 = new TargetScanResult(102, 5.0f, true);

        Assert.IsFalse(result1.Equals(result2));
        Assert.IsTrue(result1 != result2);
    }

    [Test]
    public void RadarHudPresenter_DirtyCheck_OnlyResolvesNameOnTargetChange()
    {
        var fakeHud = new FakeTargetHudView();
        var presenter = new RadarHudPresenter(fakeHud);

        // Frame 1: Muc tieu Enemy_B (ID: 2) o moc 2.0m -> Cap nhat ten "Enemy_B"
        var result1 = new TargetScanResult(2, 2.0f, true);
        presenter.OnScanResult(result1, "Enemy_B");

        Assert.AreEqual(1, presenter.FormatCount);
        Assert.AreEqual(1, fakeHud.CallCount);
        Assert.IsTrue(fakeHud.LastText.Contains("Enemy_B"));

        // Frame 2: Cung muc tieu Enemy_B, khoang cach 2.04m (trong dung sai 0.1m) -> Khong format lai
        var result2 = new TargetScanResult(2, 2.04f, true);
        presenter.OnScanResult(result2, "Ignored_Name");

        Assert.AreEqual(1, presenter.FormatCount, "Dirty-check phai chan cap nhat khi muc tieu khong doi.");
        Assert.AreEqual(1, fakeHud.CallCount);

        // Frame 3: Doi sang quai khac (ID: 3) -> Format lai va cap nhat ten moi
        var result3 = new TargetScanResult(3, 6.0f, true);
        presenter.OnScanResult(result3, "Enemy_C");

        Assert.AreEqual(2, presenter.FormatCount);
        Assert.AreEqual(2, fakeHud.CallCount);
        Assert.IsTrue(fakeHud.LastText.Contains("Enemy_C"));
    }

    [Test]
    public void GCOrchestrator_RespectsThrottleInterval()
    {
        bool firstCall = GCOrchestrator.TriggerSafeGarbageCollection(force: false);
        bool immediateCall = GCOrchestrator.TriggerSafeGarbageCollection(force: false);

        Assert.IsTrue(firstCall, "Lan goi dau tien phai thu gom thanh cong.");
        Assert.IsFalse(immediateCall, "Lan goi tiep theo ngay lap tuc phai bi chan boi bo dem gio.");
    }
}
```

---

## Bảng so sánh các giải pháp xử lý sự cố giật khung hình do GC

| Tiêu chí | Bật Incremental GC mặc định | Tối ưu vòng lặp [Zero-Alloc](https://toanlb.dev/posts/theo-duoi-zero-allocation-unity-kim-chi-nam-hay-chiec-bay/) | Điều phối dọn rác chủ động (Safe Windows) |
| --- | --- | --- | --- |
| **Bản chất kỹ thuật** | Chia nhỏ thời gian quét rác thành từng lát cắt (~3ms) vào cuối frame rảnh rỗi. | Triệt tiêu hoàn toàn việc sinh rác trong các hàm Update, [FixedUpdate](https://toanlb.dev/posts/tai-sao-khong-xu-ly-toan-bo-logic-trong-fixedupdate/), LateUpdate. | Kích hoạt GC.Collect thủ công tại các thời điểm người chơi không thao tác. |
| **Mức độ triệt tiêu giật lag** | Giảm độ dài cú giật nhưng vẫn có thể bị Full GC nếu tốc độ xả rác vượt quá lát cắt. | Triệt tiêu hoàn toàn hiện tượng GC Spike trong suốt màn chơi. | Ngăn chặn hiện tượng dọn rác đột xuất giữa những pha combat căng thẳng. |
| **Chi phí triển khai** | Rất thấp, chỉ cần bật tùy chọn trong Project Settings của Unity. | Trung bình, đòi hỏi rà soát code cẩn thận và áp dụng các API NonAlloc, [Object Pool](https://toanlb.dev/posts/instantiate-va-destroy-thuc-su-ton-o-dau-native-cpu-hay-gc/). | Thấp, chỉ cần gắn lệnh gọi vào các sự kiện mở Menu, chuyển Scene hoặc Loading. |
| **Tác động đến mã nguồn** | Không làm thay đổi cấu trúc mã nguồn C#. | Đòi hỏi chuyển đổi sang cấu trúc lưu cache, mảng tĩnh và kiểm tra biến động dữ liệu. | Đòi hỏi gắn hook vào vòng đời trạng thái game (Game State Machine). |
| **Phù hợp nhất khi nào** | Prototype nhanh, game tĩnh ít va chạm hoặc cứu vãn khẩn cấp trước ngày phát hành. | Bắt buộc đối với toàn bộ các dự án game thương mại production đòi hỏi 60 FPS cố định. | Kết hợp hoàn hảo cùng chiến lược Zero-Alloc để giữ bộ nhớ luôn ở trạng thái sạch sẽ. |

---

## Đúc kết thực tế khi vận hành dự án

Khi game gặp hiện tượng chạy mượt nhưng thỉnh thoảng lại khựng một nhịp, phản xạ đầu tiên không nên là đoán mò để tối ưu đồ họa hay chỉnh sửa code một cách vu vơ. Hãy luôn tuân thủ nguyên tắc đo đạc bằng dữ liệu thực tế:

1. **Luôn đo đạc trên máy thật:** Tuyệt đối không dựa vào số liệu của Unity Editor. Hãy build bản Development Build cắm cáp vào thiết bị để thấy được bức tranh chân thực của IL2CPP runtime.
2. **Đọc Timeline View để tìm đúng bệnh:** Xem xét kỹ các marker trên Main Thread. Nếu thủ phạm là `GC.Collect`, vấn đề chắc chắn nằm ở lượng rác tích tụ trong vòng lặp game.
3. **Giữ ngân sách GC Alloc = 0 Bytes trong Game Loop:** Thay thế toàn bộ các API sinh mảng bằng phiên bản `NonAlloc`, triệt tiêu phép cộng chuỗi trên giao diện UI bằng cơ chế kiểm tra biến động dữ liệu, và loại bỏ hoàn toàn LINQ khỏi các hàm chạy mỗi frame.
4. **Chủ động dọn dẹp tại Safe Windows:** Kết hợp điều phối việc thu gom rác chủ động vào các màn hình chuyển cảnh hoặc trạng thái tạm dừng, biến bộ nhớ rác thành thứ luôn nằm trong tầm kiểm soát của hệ thống.
