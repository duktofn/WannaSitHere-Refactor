---
title: "Instantiate và Destroy trong Unity: Rác GC có thực sự là chi phí đắt nhất?"
url: https://toanlb.dev/posts/instantiate-va-destroy-thuc-su-ton-o-dau-native-cpu-hay-gc/
date: 2026-10-31
reading_time: "~23 phút đọc"
tags: [memory-garbage-collection]
---

# Instantiate và Destroy trong Unity: Rác GC có thực sự là chi phí đắt nhất?

> Nguồn: https://toanlb.dev/posts/instantiate-va-destroy-thuc-su-ton-o-dau-native-cpu-hay-gc/  
> Ngày đăng: 31 Oct, 2026 • ~23 phút đọc

Trong quá trình phát triển game với Unity, hầu như anh em nào cũng từng trải qua cảm giác này: khi nhân vật kích hoạt một kỹ năng diện rộng, hàng loạt quái vật xuất hiện hoặc cả chùm đạn pháo phát nổ, khung hình đột ngột khựng lại trong tích tắc.

Mở Unity Profiler lên kiểm tra, chúng ta thấy một cột đỏ chót vọt lên ở hàm `Instantiate` hoặc `Destroy`. Kèm theo đó là một vài kilobyte được ghi nhận ở cột `GC Alloc`. Rất tự nhiên, kết luận quen thuộc lập tức được đưa ra: *“Instantiate và Destroy sinh ra rác làm Garbage Collector kích hoạt gây giật lag, phải viết Object Pool ngay để dọn sạch GC Alloc!”*

Nhưng nếu nhìn kỹ lại các con số trên CPU Profiler, chúng ta sẽ nhận ra một nghịch lý kỳ lạ. Một lệnh `Instantiate` nhân bản một Prefab phức tạp có thể ngốn từ 8ms đến 15ms thời gian của Main Thread, trong khi lượng `GC Alloc` hiển thị chỉ vỏn vẹn 1KB đến 2KB. Trong môi trường C# của Unity, việc cấp phát 1KB bộ nhớ được xử lý bởi [Boehm GC](https://toanlb.dev/posts/tai-sao-gc-da-thu-gom-nhung-ram-khong-giam-heap-fragmentation/) thông qua việc tìm một ô nhớ phù hợp trong danh sách ô nhớ tự do (size-segregated free list). Thao tác này tuy có thể gây phân mảnh hoặc khóa mutex luồng khi bộ nhớ cạn, nhưng trên một Managed Heap đang ổn định, nó diễn ra cực nhanh và chỉ chiếm một phần rất nhỏ trong khung thời gian của frame.

Vậy hơn 95% thời gian xử lý còn lại của `Instantiate` đã biến đi đâu? Tại sao gọi `Destroy` nhưng RAM tổng của game trên thiết bị không hề giảm ngay lập tức? Liệu rác GC có thực sự là thủ phạm lớn nhất, hay nó chỉ là một con tốt thí chịu tội thay cho những chi phí khổng lồ nằm sâu dưới tầng C++ Native của Unity Engine?

---

## Bản chất kiến trúc: Dual Memory và Managed Shell

Để hiểu cội nguồn chi phí của `Instantiate` và `Destroy`, trước hết chúng ta phải nắm vững kiến trúc bộ nhớ kép (Dual Memory Architecture) của Unity.

Mỗi khi chúng ta làm việc với một đối tượng kế thừa từ `UnityEngine.Object` (như `GameObject`, `Transform`, `MonoBehaviour`, `Rigidbody`, `MeshRenderer`), đối tượng đó thực chất bao gồm hai phần tách biệt hoàn toàn nằm ở hai vùng nhớ khác nhau:

```mermaid
flowchart LR
    subgraph MANAGED["1. Managed Heap (C# Runtime)"]
        direction TB
        M1["Managed Shell (Vỏ bọc C#)"]
        M2["IntPtr m_CachedPtr (8 bytes con trỏ)"]
        M3["Trường dữ liệu C# thuần"]
        M1 --> M2
        M1 --> M3
    end

    subgraph NATIVE["2. Native C++ Memory (Unity Engine)"]
        direction TB
        N1["Native GameObject C++"]
        N2["Cấu trúc Transform C++"]
        N3["Dữ liệu Mesh, PhysX Body, Render Node"]
        N1 --> N2
        N1 --> N3
    end

    M2 -->|"Internal Call (icall) trỏ xuống"| N1
```

1. **Native C++ Object:** Toàn bộ dữ liệu thực thi lõi của đối tượng (dữ liệu hình học, ma trận Transform, liên kết Scene Graph, bounding box của PhysX, render states) nằm hoàn toàn ở tầng C++ Native do engine quản lý qua các bộ cấp phát bộ nhớ riêng biệt.
2. **Managed Shell (Vỏ bọc C#):** Một đối tượng C# rất nhẹ nằm trên Managed Heap. Nhiệm vụ chính của nó là lưu trữ một con trỏ địa chỉ `IntPtr m_CachedPtr` trỏ trực tiếp xuống đối tượng C++ bên dưới thông qua các Internal Calls (`icall`), cùng với các trường dữ liệu do anh em khai báo trong script.

Khi Unity Profiler hiển thị `GC Alloc` ở hàm `Instantiate`, lượng rác đó **chính là chi phí tạo ra các Managed Shell** này để mã nguồn C# có thể giao tiếp được với các đối tượng C++ mới sinh ra. Chi phí này thường chỉ dao động từ vài chục đến vài trăm bytes cho mỗi component.

Mọi gánh nặng thực sự khiến Main Thread bị nghẽn lại đều nằm ở chuỗi xử lý ngầm bên dưới tầng C++.

---

## Mổ xẻ 4 tầng chi phí ẩn của Instantiate

Khi chúng ta gọi `Instantiate(prefab)`, Unity không thực hiện một lệnh sao chép vùng nhớ thông thường (`memcpy`). Thay vào đó, engine phải thực thi một chuỗi các tác vụ tuần tự và đồng bộ trên Main Thread.

```mermaid
flowchart LR
    subgraph PHASE1["1. C++ Clone & Fixup"]
        direction TB
        P1A["Serialize Prefab ra Binary Buffer"]
        P1B["Deserialize thành Native C++ Object"]
        P1C["Patch Internal vs External Reference"]
        P1A --> P1B --> P1C
    end

    subgraph PHASE2["2. Scene & Hierarchy"]
        direction TB
        P2A["Chèn vào Scene Graph"]
        P2B["Tính toán lại World Matrix"]
        P2C["Đăng ký PhysX BVH & Culling List"]
        P2A --> P2B --> P2C
    end

    subgraph PHASE3["3. Lifecycle Dispatch"]
        direction TB
        P3A["Tạo Managed Shell trên Heap"]
        P3B["Native-to-Managed Thunk Call"]
        P3C["Thực thi Awake & OnEnable"]
        P3A --> P3B --> P3C
    end

    PHASE1 --> PHASE2 --> PHASE3
```

### 1. Quá trình Tuần tự hóa và Chắp nối Tham chiếu (Serialization & Reference Fixup)

Bản thân một Prefab lưu trên đĩa hoặc nạp vào RAM thực chất là một khối dữ liệu đã được tuần tự hóa (serialized data stream).

Khi nhận lệnh nhân bản, engine phải giải tuần tự hóa (deserialize) khối dữ liệu đó để dựng lại toàn bộ cây đối tượng C++. Sau khi các đối tượng C++ mới được tạo xong, engine phải thực hiện một lượt quét đồ thị cực kỳ tốn kém gọi là **Reference Fixup (Chắp nối tham chiếu)**:

- **Internal Reference (Tham chiếu nội bộ):** Nếu trong Prefab, Component A trỏ tới Component B trên một GameObject con, engine phải duyệt qua toàn bộ bảng ánh xạ con trỏ để sửa lại tham chiếu sao cho Component A mới trỏ đúng vào Component B mới được nhân bản, chứ không phải trỏ ngược về Component B của Prefab gốc.
- **External Reference (Tham chiếu bên ngoài):** Nếu Component trỏ tới một asset dùng chung (Texture, Mesh, Material, [ScriptableObject](https://toanlb.dev/posts/khi-nao-dung-prefab-khi-nao-json-khi-nao-scriptableobject/)), engine phải giữ nguyên con trỏ tới asset gốc đó.

Nếu Prefab của chúng ta có cấu trúc phân cấp (hierarchy) lồng nhau sâu 5 - 7 tầng, chứa hàng chục component và nhiều liên kết chéo, chi phí duyệt cây và vá địa chỉ con trỏ này tăng lên rất nhanh.

### 2. Cấp phát bộ nhớ Native (Native Allocations)

Khác với Managed Heap vốn tìm ô nhớ trên Free List, bộ cấp phát Native C++ của Unity phải xin bộ nhớ động từ hệ thống thông qua các pool bộ nhớ phân tán.

Mỗi `Transform`, `MeshFilter`, `MeshRenderer`, `BoxCollider`, `AudioSource` đều yêu cầu các khối nhớ native độc lập kèm header metadata, kiểm tra phân mảnh và đồng bộ hóa thread-safe. Cấp phát 50 khối nhớ native phân mảnh tốn nhiều chu kỳ CPU hơn hàng chục lần so với việc cấp phát vài đối tượng C# trên Managed Heap.

### 3. Đăng ký Hệ thống con: Transform, Physics và Culling

Một đối tượng sau khi sinh ra chưa thể hoạt động ngay mà phải được tích hợp vào toàn bộ guồng quay của engine:

- **Transform Hierarchy & Matrix Dirtying:** Đối tượng mới được móc nối vào danh sách liên kết của Scene. Mọi ma trận biến đổi không gian (Local to World Matrix) của toàn bộ các nút con bị đánh dấu bẩn (dirty) và phải tính toán lại.
- **Physics Broadphase Registration:** Nếu đối tượng chứa `Collider` hoặc `Rigidbody`, PhysX phải chèn hình học của nó vào cấu trúc gia tốc không gian (Bounding Volume Hierarchy - BVH). Việc chèn một khối hình mới vào cây BVH đòi hỏi tính toán phân vùng lại các node lân cận ngay trên Main Thread.
- **Culling & Render Lists:** Engine thêm các Renderer mới vào danh sách đối tượng cần tính toán culling, shadow casters và sắp xếp thứ tự vẽ.

### 4. Tạo Managed Shell và kích hoạt Lifecycle Callbacks

Sau khi tầng C++ hoàn tất, engine mới tạo các Managed Shell trên Managed Heap và thực hiện các lời gọi ngược từ C++ lên C# (Native-to-Managed Thunk) để kích hoạt `Awake()` và `OnEnable()`.

Đây chính là nơi mã nguồn của chúng ta thường vô tình “đổ thêm dầu vào lửa”. Rất nhiều đoạn code tiện tay đặt các lệnh nặng nề bên trong `Awake()` hoặc `OnEnable()`:

- Gọi `GetComponent<T>()` hoặc `GetComponentsInChildren<T>()` lặp đi lặp lại.
- Gọi các hàm tìm kiếm tốn kém như `GameObject.Find()` hoặc `FindObjectOfType<T>()`.
- Khởi tạo mảng, xử lý chuỗi string, hoặc thực hiện tính toán cấu hình.

Tất cả những chi phí này bị dồn ứ lại đúng vào frame mà `Instantiate` được gọi, khiến Main Thread vượt ngưỡng thời gian 16.6ms (cho 60 FPS) và tạo ra một cú khựng hình rõ rệt.

### Kỹ thuật tối ưu kinh điển: Instantiate Prefab ở trạng thái Inactive

Từ cơ chế kích hoạt lifecycle ở trên, giới làm game Unity có một kỹ thuật tối ưu kinh điển rất hiệu quả: **Instantiate một Prefab đang ở trạng thái Inactive (`prefab.activeSelf == false`)**.

Khi bản thân asset Prefab được lưu ở trạng thái tắt (tích bỏ chọn Active checkbox trong Inspector của Prefab gốc), lệnh `Instantiate(inactivePrefab)` vẫn thực hiện đầy đủ việc giải tuần tự hóa Native C++ và chắp nối tham chiếu con trỏ, **nhưng Unity hoàn toàn KHÔNG gọi `Awake()` và `OnEnable()`** trong frame đó.

Điều này mở ra cho chúng ta một lợi thế kiến trúc rất lớn:

1. Có thể truyền dependency, tiêm tham số khởi tạo, hoặc gán cấu hình một cách trật tự mà không sợ xung đột thứ tự vòng đời giữa các script.
2. Cho phép chủ động gọi `gameObject.SetActive(true)` vào frame sau hoặc rải rác kích hoạt từng đối tượng qua nhiều frame kế tiếp, triệt tiêu hoàn toàn hiện tượng tụt FPS do hàng loạt script cùng chạy khởi tạo đồng loạt.

---

## Hiểu lầm phổ biến: Instantiate có đẩy dữ liệu lên GPU không?

Một thắc mắc kinh điển mà nhiều anh em thường đặt ra khi thấy giật khung hình là: *“Liệu Instantiate có phải đẩy Mesh và Texture lên VRAM của GPU nên mới bị nghẽn không?”*

Câu trả lời dứt khoát là **không**.

Mesh, Texture, Shader và AudioClip là các asset tài nguyên dùng chung. Khi chúng ta nạp Prefab vào bộ nhớ (thông qua nạp Scene, nạp [Addressables](https://toanlb.dev/posts/resources-assetbundle-sang-addressables-thay-doi-cong-cu-hay-tu-duy/) hay AssetBundle), toàn bộ dữ liệu đỉnh của Mesh và các mipmap của Texture đã được tải sẵn lên VRAM của GPU từ trước đó.

Bản sao mới sinh ra từ `Instantiate` chỉ đơn thuần nắm giữ con trỏ trỏ tới vùng nhớ GPU đã tồn tại sẵn. Quá trình `Instantiate` hoàn toàn không nhân bản dữ liệu trên VRAM và không phát sinh băng thông truyền tải dữ liệu đồ họa qua bus PCIe.

Những cú khựng hình bị quy chụp oan cho GPU thực chất xuất phát từ hai nguyên nhân khác:

1. **Biên dịch Shader Variant (Shader Variant Compilation):** Nếu Prefab mới sinh ra sử dụng một tập hợp từ khóa shader (Shader Keywords) chưa từng xuất hiện trên khung hình trước đó trong phiên chơi, driver của GPU sẽ buộc phải dừng lại để biên dịch mã nguồn shader đó ra mã máy GPU ngay trước lệnh vẽ đầu tiên.
2. **Cạm bẫy truy cập `renderer.material`:** Nếu trong code khởi tạo, chúng ta tiện tay viết `myRenderer.material.color = Color.red;` thay vì dùng `sharedMaterial` hoặc [`MaterialPropertyBlock`](https://toanlb.dev/posts/renderer-material-vs-renderer-sharedmaterial-materialpropertyblock/), Unity sẽ tự động nhân bản một instance Material hoàn toàn mới ở tầng C++. Thao tác này vừa tốn CPU cấp phát, vừa phá vỡ khả năng gom nhóm của [SRP Batcher](https://toanlb.dev/posts/static-batching-gpu-instancing-srp-batcher-ban-chat-va-trade-off/) hoặc GPU Instancing, khiến số lượng SetPass Call tăng vọt.

---

## Mổ xẻ Destroy: Cơ chế Trì hoãn và Cạm bẫy “Fake Null”

Khi chúng ta gọi `Destroy(myObject)`, chuyện gì thực sự xảy ra?

Nhiều người nghĩ rằng gọi `Destroy` là bộ nhớ của đối tượng sẽ được giải phóng ngay lập tức. Nhưng thực tế, `Destroy` trong Unity hoạt động theo cơ chế **trì hoãn (deferred destruction)**:

```mermaid
flowchart LR
    subgraph CALL["1. Gọi Destroy()"]
        direction TB
        C1["Đưa vào Hàng đợi Hủy"]
        C2["Đối tượng vẫn tồn tại trong Frame"]
        C1 --> C2
    end

    subgraph CLEANUP["2. Dọn Dẹp Cuối Frame"]
        direction TB
        D1["Gỡ khỏi Hierarchy & Physics"]
        D2["Hủy Native C++ Object"]
        D3["Set IntPtr m_CachedPtr = 0"]
        D1 --> D2 --> D3
    end

    subgraph LEAK["3. Cạm Bẫy Fake Null"]
        direction TB
        L1["myObj == null trả về true"]
        L2["Managed Shell còn sống trên Heap"]
        L3["Chưa thể thu gom nếu còn Reference"]
        L1 --> L2 --> L3
    end

    CALL --> CLEANUP --> LEAK
```

### Tại sao Unity phải trì hoãn việc hủy đối tượng?

Nếu Unity hủy đối tượng C++ ngay tại thời điểm gọi lệnh `Destroy`, một script khác chạy sau đó trong cùng một frame (ví dụ trong `Update` hoặc `LateUpdate`) khi truy cập vào đối tượng vừa bị hủy sẽ gặp lỗi truy cập vùng nhớ chết (use-after-free) hoặc văng game do crash tầng native.

Vì vậy, Unity chỉ đánh dấu đối tượng vào một hàng đợi dọn dẹp. Quá trình hủy thực sự chỉ diễn ra vào cuối chu trình frame (sau khi toàn bộ các hàm `Update` và `LateUpdate` kết thúc, ngay trước giai đoạn rendering). Lúc này, engine mới thực hiện:

- Kích hoạt `OnDisable()` và `OnDestroy()` trên các component.
- Tháo gỡ đối tượng khỏi Scene Graph và cấu trúc Broadphase của PhysX.
- Giải phóng vùng nhớ Native C++.
- Đặt con trỏ native `m_CachedPtr` trong Managed Shell về giá trị 0.

### Hiểm họa “Fake Null” và Leaked Managed Shell

Đây là nguồn gốc của một trong những lỗi rò rỉ bộ nhớ phổ biến nhất trong các dự án Unity.

Unity cố tình nạp chồng (overload) toán tử so sánh bằng `==` cho class `UnityEngine.Object`. Khi chúng ta viết câu lệnh kiểm tra:

```csharp
// Class minh họa sự khác biệt giữa phép so sánh của Unity và .NET CLR
public class FakeNullInspector
{
    public static void DemonstrateFakeNull(Component targetComponent)
    {
        // Giả sử targetComponent vừa bị gọi Destroy() và đã giải phóng C++ Native ở cuối frame

        // 1. Phép so sánh == của Unity nạp chồng kiểm tra con trỏ Native C++ (m_CachedPtr == 0)
        // Trả về true vì phần Native C++ bên dưới đã bị hủy hoàn toàn!
        bool isUnityNull = (targetComponent == null);

        // 2. Phép so sánh tham chiếu thuần túy của .NET kiểm tra trực tiếp trên Managed Heap
        // Trả về false vì Managed Shell bằng C# vẫn đang tồn tại và bị giữ reference!
        bool isRealNull = object.ReferenceEquals(targetComponent, null);
    }
}
```

Toán tử `==` của Unity không kiểm tra xem đối tượng C# có thực sự là null trên Managed Heap hay không. Thay vào đó, nó kiểm tra xem **con trỏ C++ `m_CachedPtr` trỏ xuống tầng native có bằng 0 hoặc đối tượng native đã bị hủy hay chưa**.

Nếu đối tượng native đã bị hủy, `targetComponent == null` sẽ trả về `true`. Nhưng nếu mã nguồn của chúng ta vẫn còn giữ tham chiếu tới `targetComponent` ở một nơi nào đó (ví dụ: lưu trong một `List<T>`, một Dictionary của [Singleton](https://toanlb.dev/posts/tai-sao-du-an-lon-han-che-dung-singleton/), hoặc đăng ký vào một C# Event mà quên hủy đăng ký `-=`), thì **Managed Shell bằng C# vẫn nằm nguyên vẹn trên Managed Heap!**

Tình trạng này được gọi là **Leaked Managed Shell** (vỏ bọc bị rò rỉ). Bộ thu gom rác hoàn toàn bất lực không thể dọn dẹp nó vì vẫn còn GC Root giữ tham chiếu mạnh tới vỏ C# này. Toàn bộ các mảng dữ liệu, chuỗi string hoặc biến cấu hình nằm trong component đó sẽ tiếp tục chiếm dụng RAM của game mà chúng ta không hề hay biết.

---

## Code sample thực tế: Từ cách làm tiện tay đến Quản lý Vòng đời Tối ưu

Để thấy rõ sự khác biệt giữa việc phó mặc cho `Instantiate`/`Destroy` và việc kiểm soát chặt chẽ vòng đời đối tượng, chúng ta hãy đặt vào bối cảnh một dự án thực tế: Một tựa game bắn súng góc nhìn từ trên xuống (Top-down Swarm Shooter) có hàng trăm viên đạn năng lượng được bắn ra mỗi giây.

Ràng buộc kỹ thuật đặt ra rất rõ ràng: Game phải duy trì ổn định 60 FPS trên các thiết bị di động tầm trung, thời gian xử lý khung hình không vượt quá 16.6ms, và mức GC Alloc trong vòng lặp chiến đấu phải được triệt tiêu hoàn toàn về 0 bytes.

### Cách tiếp cận ban đầu: Tiện nhưng dính bẫy hiệu năng

Trong giai đoạn đầu phát triển tính năng, việc gọi trực tiếp `Instantiate` khi bắn và `Destroy` khi va chạm là giải pháp nhanh nhất để kiểm tra gameplay:

```csharp
using UnityEngine;

// Cách làm tiện tay ban đầu: Sinh và hủy liên tục trong vòng lặp game
public class NaiveProjectileEmitter : MonoBehaviour
{
    [SerializeField] private GameObject _projectilePrefab;
    [SerializeField] private Transform _firePoint;
    [SerializeField] private float _projectileLifetime = 2.0f;

    public void FireBullet(Vector3 direction, float speed)
    {
        // GÂY NGHẼN: Tốn CPU Main Thread cho C++ Deserialization,
        // cấp phát Native Memory, tính lại Transform Hierarchy và PhysX BVH
        GameObject bullet = Instantiate(_projectilePrefab, _firePoint.position, Quaternion.identity);

        Rigidbody rb = bullet.GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.linearVelocity = direction * speed;
        }

        // BẪY HIỆU NĂNG & RÒ RỈ: Viên đạn tiếp tục tồn tại 2 giây trong Scene,
        // ngốn CPU tính ma trận Transform và PhysX broadphase trước khi được
        // đưa vào hàng đợi hủy ở cuối frame của 2 giây sau đó.
        // Nếu bất kỳ script nào còn giữ biến 'bullet', nó sẽ biến thành Leaked Managed Shell!
        Destroy(bullet, _projectileLifetime);
    }
}
```

Khi mật độ đạn tăng lên 50 - 100 viên cùng lúc, mỗi frame đều có hàng chục lệnh `Instantiate` và `Destroy` xen kẽ. Main Thread liên tục bị vắt kiệt để giải tuần tự hóa và tái cấu trúc cây Scene Graph, khiến game tụt khung hình thảm hại dù Profiler chỉ báo vài kilobyte rác GC.

### Giải pháp Kiến trúc: Quản lý Vòng đời và Reset Trạng thái với `UnityEngine.Pool`

Để giải quyết triệt để vấn đề, chúng ta:

1. Tạo component `PooledProjectile` gắn trực tiếp trên Prefab, chủ động reset triệt để các trạng thái của `Rigidbody` và `TrailRenderer`.
2. Sử dụng thư viện chuẩn **`UnityEngine.Pool.ObjectPool<T>`** (tích hợp sẵn từ Unity 2021 đến Unity 6) để quản lý vòng đời mượt mà, hỗ trợ kiểm tra an toàn `collectionCheck` chống release 2 lần.
3. Đồng bộ hóa việc bật tắt `SetActive()` gắn liền với quy trình dọn dẹp trạng thái.

```csharp
using UnityEngine;
using UnityEngine.Pool;

// Component gắn trực tiếp trên Prefab viên đạn
public class PooledProjectile : MonoBehaviour
{
    [SerializeField] private Rigidbody _rigidbody;
    [SerializeField] private TrailRenderer _trailRenderer;

    private IObjectPool<PooledProjectile> _pool;
    private float _lifetime;
    private float _timer;

    public void SetPool(IObjectPool<PooledProjectile> pool)
    {
        _pool = pool;
    }

    public void OnSpawn(Vector3 position, Vector3 direction, float speed, float lifetime)
    {
        transform.position = position;
        transform.forward = direction;
        _lifetime = lifetime;
        _timer = 0f;

        if (_rigidbody != null)
        {
            _rigidbody.linearVelocity = direction.normalized * speed;
            _rigidbody.angularVelocity = Vector3.zero;
        }
    }

    // BẮT BUỘC: Reset toàn bộ trạng thái tồn dư trước khi trả về Pool
    public void OnDespawn()
    {
        // 1. Triệt tiêu vận tốc dư thừa của Rigidbody để đạn không bị giật quán tính lần bắn sau
        if (_rigidbody != null)
        {
            _rigidbody.linearVelocity = Vector3.zero;
            _rigidbody.angularVelocity = Vector3.zero;
        }

        // 2. Dọn sạch vết tia sáng để không bị kéo vệt xuyên màn hình từ vị trí cũ
        if (_trailRenderer != null)
        {
            _trailRenderer.Clear();
        }
    }

    private void Update()
    {
        _timer += Time.deltaTime;
        if (_timer >= _lifetime)
        {
            ReturnToPool();
        }
    }

    public void ReturnToPool()
    {
        if (_pool != null)
        {
            _pool.Release(this);
        }
    }
}

// Bộ phát đạn chuẩn công nghiệp sử dụng UnityEngine.Pool.ObjectPool
public class OptimizedProjectileEmitter : MonoBehaviour
{
    [SerializeField] private PooledProjectile _projectilePrefab;
    [SerializeField] private Transform _firePoint;
    [SerializeField] private int _defaultCapacity = 50;
    [SerializeField] private int _maxPoolSize = 200;

    private IObjectPool<PooledProjectile> _pool;

    private void Awake()
    {
        // Khởi tạo ObjectPool chuẩn của Unity Engine (Unity 2021+ & Unity 6)
        _pool = new ObjectPool<PooledProjectile>(
            createFunc: CreatePooledItem,
            actionOnGet: OnTakeFromPool,
            actionOnRelease: OnReturnedToPool,
            actionOnDestroy: OnDestroyPoolObject,
            collectionCheck: true, // Bật kiểm tra để ném Exception nếu code lỡ tay Release 2 lần
            defaultCapacity: _defaultCapacity,
            maxSize: _maxPoolSize
        );
    }

    private PooledProjectile CreatePooledItem()
    {
        var projectile = Instantiate(_projectilePrefab);
        projectile.SetPool(_pool);
        return projectile;
    }

    private void OnTakeFromPool(PooledProjectile projectile)
    {
        projectile.gameObject.SetActive(true);
    }

    private void OnReturnedToPool(PooledProjectile projectile)
    {
        projectile.OnDespawn();
        projectile.gameObject.SetActive(false);
    }

    private void OnDestroyPoolObject(PooledProjectile projectile)
    {
        Destroy(projectile.gameObject);
    }

    public void FireBullet(Vector3 direction, float speed, float lifetime)
    {
        PooledProjectile bullet = _pool.Get();
        bullet.OnSpawn(_firePoint.position, direction, speed, lifetime);
    }
}
```

### Kiểm chứng Kỹ thuật Tự động với NUnit

Để chứng minh cơ chế quản lý vòng đời của `UnityEngine.Pool.ObjectPool<T>` hoạt động chính xác, đảm bảo triệt tiêu vận tốc dư thừa và ném lỗi an toàn khi vi phạm `collectionCheck`, chúng ta thiết lập bộ kiểm thử tự động sau:

```csharp
using System;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Pool;

// Contract trạng thái vòng đời có thể kiểm thử độc lập
public interface IResettableProjectile
{
    bool IsActive { get; }
    Vector3 Position { get; }
    Vector3 Velocity { get; }
    void Initialize(Vector3 position, Vector3 direction, float speed);
    void ResetPhysicsAndTrail();
}

// Class mô phỏng phục vụ kiểm thử đơn vị độc lập
public class MockSimulationProjectile : IResettableProjectile
{
    public bool IsActive { get; private set; }
    public Vector3 Position { get; private set; }
    public Vector3 Velocity { get; private set; }

    public void Initialize(Vector3 position, Vector3 direction, float speed)
    {
        Position = position;
        Velocity = direction.normalized * speed;
        IsActive = true;
    }

    public void ResetPhysicsAndTrail()
    {
        // Mô phỏng logic dọn dẹp linearVelocity và TrailRenderer.Clear()
        Position = Vector3.zero;
        Velocity = Vector3.zero;
        IsActive = false;
    }
}

[TestFixture]
public class ProjectilePoolLifecycleTests
{
    [Test]
    public void ObjectPool_GetAndSpawn_InitializesVelocityCorrectly()
    {
        var pool = new ObjectPool<MockSimulationProjectile>(
            createFunc: () => new MockSimulationProjectile(),
            actionOnGet: p => {},
            actionOnRelease: p => p.ResetPhysicsAndTrail(),
            actionOnDestroy: null,
            collectionCheck: true,
            defaultCapacity: 10,
            maxSize: 50
        );

        var bullet = pool.Get();
        bullet.Initialize(Vector3.zero, Vector3.forward, 30f);

        Assert.IsTrue(bullet.IsActive);
        Assert.AreEqual(new Vector3(0, 0, 30), bullet.Velocity);
        Assert.AreEqual(Vector3.zero, bullet.Position);
    }

    [Test]
    public void ObjectPool_Release_ResetsResidualVelocityToZero()
    {
        var pool = new ObjectPool<MockSimulationProjectile>(
            createFunc: () => new MockSimulationProjectile(),
            actionOnGet: null,
            actionOnRelease: p => p.ResetPhysicsAndTrail(),
            actionOnDestroy: null,
            collectionCheck: true,
            defaultCapacity: 5,
            maxSize: 20
        );

        var bullet = pool.Get();
        bullet.Initialize(new Vector3(10, 5, 2), Vector3.up, 50f);

        // Trả về pool: verify vận tốc và trạng thái được dọn sạch hoàn toàn
        pool.Release(bullet);

        Assert.IsFalse(bullet.IsActive);
        Assert.AreEqual(Vector3.zero, bullet.Velocity);
        Assert.AreEqual(Vector3.zero, bullet.Position);
    }

    [Test]
    public void ObjectPool_DoubleRelease_ThrowsInvalidOperationException()
    {
        var pool = new ObjectPool<MockSimulationProjectile>(
            createFunc: () => new MockSimulationProjectile(),
            actionOnGet: null,
            actionOnRelease: p => p.ResetPhysicsAndTrail(),
            actionOnDestroy: null,
            collectionCheck: true, // collectionCheck bắt lỗi phát tán đối tượng trùng lặp
            defaultCapacity: 5,
            maxSize: 10
        );

        var bullet = pool.Get();
        pool.Release(bullet);

        // Trả lại lần thứ 2: collectionCheck của Unity phải ném exception để bảo vệ pool
        Assert.Throws<InvalidOperationException>(() =>
        {
            pool.Release(bullet);
        });
    }

    [Test]
    public void ObjectPool_ExceedingMaxSize_DestroysOverflowInstance()
    {
        int destroyedCount = 0;
        var pool = new ObjectPool<MockSimulationProjectile>(
            createFunc: () => new MockSimulationProjectile(),
            actionOnGet: null,
            actionOnRelease: p => p.ResetPhysicsAndTrail(),
            actionOnDestroy: p => destroyedCount++,
            collectionCheck: true,
            defaultCapacity: 1,
            maxSize: 1 // Chỉ cho phép tối đa 1 phần tử nằm chờ trong pool
        );

        var b1 = pool.Get();
        var b2 = pool.Get();

        pool.Release(b1); // b1 vào pool (count = 1)
        pool.Release(b2); // b2 vượt maxSize -> kích hoạt actionOnDestroy

        Assert.AreEqual(1, destroyedCount);
    }
}
```

---

## Cái giá thật sự của Object Pool: Không có bữa trưa nào miễn phí

Đến đây, nhiều anh em sẽ nghĩ: *“Vậy thì cứ đưa toàn bộ mọi thứ trong game vào Object Pool là xong, không bao giờ phải bận tâm về Instantiate hay Destroy nữa!”*

Nhưng trong kỹ thuật phần mềm, mọi giải pháp đều đi kèm cái giá phải trả:

### 1. Chi phí của `SetActive(true)` và `SetActive(false)`

Object Pool giúp chúng ta triệt tiêu được chi phí giải tuần tự hóa Prefab và xin cấp phát bộ nhớ Native. Nhưng mỗi khi lấy một đối tượng ra khỏi Pool hoặc trả về, chúng ta hầu như luôn phải gọi `gameObject.SetActive(true)` hoặc `SetActive(false)`.

Việc chuyển đổi trạng thái active vẫn bắt buộc Unity phải:

- Duyệt đệ quy qua toàn bộ cây Transform con.
- Đăng ký hoặc hủy đăng ký các component vào vòng lặp Render và Physics.
- Kích hoạt đồng loạt `OnEnable()` hoặc `OnDisable()` trên mọi MonoBehaviour đi kèm.

Nếu bên trong `OnEnable()` của prefab vẫn chứa các phép tính nặng, các lệnh tìm kiếm `GetComponent` hoặc khởi tạo dữ liệu, thì dù dùng Pool, game của chúng ta vẫn sẽ giật hình như thường.

### 2. Gánh nặng RAM và Hiện tượng High-Water Mark

Khi sử dụng `Instantiate` và `Destroy`, bộ nhớ RAM có thể tăng giảm linh hoạt theo màn chơi. Nhưng khi áp dụng Object Pool, đặc biệt là chiến lược Pre-warm (khởi tạo trước hàng trăm đối tượng lúc vào Scene), toàn bộ dung lượng Native Memory và Managed Shell của các đối tượng đó sẽ **bị giữ chặt trên RAM suốt toàn bộ màn chơi**.

Nếu chúng ta cấu hình pool quá hào phóng (ví dụ dự phòng sẵn 500 quái vật và 2.000 viên đạn), tổng mức chiếm dụng RAM của game sẽ chạm đỉnh High-Water Mark rất cao ngay từ đầu, khiến game có nguy cơ bị hệ điều hành tiêu diệt trên các thiết bị di động bộ nhớ yếu.

### 3. Bẫy Tồn dư Trạng thái (Residual State Bugs)

Khi dùng `Destroy`, mọi trạng thái cũ của đối tượng đều biến mất. Nhưng với Pool, đối tượng được tái sử dụng nguyên vẹn. Chỉ cần quên reset một trường dữ liệu nhỏ, lỗi logic kỳ quặc sẽ xuất hiện:

- **Rigidbody:** Quên đặt lại `linearVelocity = Vector3.zero` khiến viên đạn vừa lấy ra khỏi nòng súng đã bay với vận tốc của lần bắn trước.
- **TrailRenderer:** Quên gọi `trailRenderer.Clear()` trước khi dịch chuyển vị trí khiến một vệt tia sáng bị kéo dài xuyên qua màn hình từ tọa độ chết cũ tới tọa độ xuất hiện mới.
- **ParticleSystem:** Quên gọi `particleSystem.Clear()` làm các hạt bụi cũ nhấp nháy trên màn hình.
- **Async Task & Tweens:** Một chuỗi chuyển động DOTween hoặc hàm `async` đang chạy dở chưa bị hủy khi object trả về Pool sẽ tiếp tục điều khiển đối tượng mới, gây xung đột vị trí nghiêm trọng.

---

## Bảng so sánh Đánh đổi: Lựa chọn Giải pháp Khởi tạo theo Quy mô

Không có một giải pháp nào là tối ưu tuyệt đối cho mọi tình huống. Tùy thuộc vào tần suất sinh hủy và yêu cầu khung hình của từng phân hệ, chúng ta có bảng đánh đổi kỹ thuật sau:

| Tiêu chí kỹ thuật | `Instantiate` & `Destroy` trực tiếp | Static Object Pool (Pre-warm cố định) | Dynamic Auto-scaling Pool | `InstantiateAsync` (Unity 6 / 2023+) |
| --- | --- | --- | --- | --- |
| **Chi phí CPU Main Thread** | Rất cao (Spike đột ngột khi sinh số lượng lớn) | Rất thấp (Chỉ tốn chi phí của hàm `OnEnable`) | Thấp khi tái sử dụng, thỉnh thoảng spike nếu phình pool | Rất thấp (Rải đều chi phí nạp qua nhiều frame) |
| **Chi phí RAM ban đầu** | Tối thiểu (Dùng đến đâu cấp phát đến đó) | Rất cao (Chiếm dụng RAM cố định theo dung lượng pool) | Trung bình (Tự động mở rộng khi cần) | Thấp (Chỉ nạp đối tượng khi có yêu cầu) |
| **Nguy cơ lỗi tồn dư trạng thái** | Không có (Mỗi đối tượng là một bản thể mới) | Rất cao (Bắt buộc phải reset thủ công toàn bộ component) | Rất cao (Phải xử lý logic dọn dẹp kỹ lưỡng) | Không có (Bản thể hoàn toàn mới) |
| **Độ phức tạp mã nguồn** | Cực kỳ đơn giản, nhanh gọn | Cần viết thêm code quản lý Pool và logic Reset | Phức tạp nhất (Cần thuật toán co giãn pool) | Đơn giản, dùng API bất đồng bộ có sẵn |
| **Ngữ cảnh sử dụng phù hợp** | Boss xuất hiện 1 lần, mở Popup UI, chuyển Scene | Đạn bay, quái vật swarm, hiệu ứng máu me va chạm liên tục | Hệ số lượng biến thiên mạnh, entity có thể spawn đột biến | Nạp trước phòng ải tiếp theo, tải nhân vật đồng đội vào Scene |

---

## Đúc kết thực tế

Nhìn nhận lại toàn bộ bức tranh kỹ thuật, chúng ta có thể rút ra những nguyên lý cốt lõi khi đối mặt với bài toán tối ưu hiệu năng trong Unity:

1. **Đừng đổ oan cho Garbage Collector:** Lượng rác `GC Alloc` hiển thị ở hàm `Instantiate` thực chất chỉ là chiếc vỏ bọc C# mỏng manh (Managed Shell) chiếm vài phần trăm chi phí. Thủ phạm thực sự làm tụt khung hình nằm ở tầng C++ Native: giải tuần tự hóa Prefab, cấp phát bộ nhớ native, chắp nối liên kết con trỏ, và đăng ký lại cấu trúc BVH của PhysX.
2. **`Destroy` không xóa ngay lập tức:** Lệnh hủy luôn được trì hoãn tới cuối frame. Nếu code C# vẫn còn lưu giữ tham chiếu tới đối tượng đã hủy, vỏ bọc C# sẽ biến thành Leaked Managed Shell nằm lại vĩnh viễn trên Heap, dù câu lệnh `myObj == null` vẫn trả về `true`.
3. **Object Pool không miễn phí:** Pool giúp triệt tiêu gánh nặng cấp phát Native, nhưng đổi lại bằng việc đánh đổi RAM cố định và chi phí duyệt cây của `SetActive()`. Nếu game đã dùng Pool mà vẫn giật lag, hãy kiểm tra ngay những dòng code nằm trong `OnEnable()`.
4. **Tận dụng công cụ hiện đại:** Với các đối tượng nặng cần sinh ra giữa trận đấu mà không thể đưa vào Pool (như một căn phòng mới hoặc nhân vật mới), hãy cân nhắc sử dụng API `Object.InstantiateAsync()` của Unity 6 để rải đều gánh nặng tính toán ra các worker thread, giữ cho Main Thread luôn mượt mà.
