---
title: "Resources, AssetBundle sang Addressables: Thay đổi công cụ hay tư duy quản lý tài nguyên?"
url: https://toanlb.dev/posts/resources-assetbundle-sang-addressables-thay-doi-cong-cu-hay-tu-duy/
date: 2026-11-01
reading_time: "~21 phút đọc"
tags: [memory-garbage-collection, kien-truc-dependency]
---

# Resources, AssetBundle sang Addressables: Thay đổi công cụ hay tư duy quản lý tài nguyên?

> Nguồn: https://toanlb.dev/posts/resources-assetbundle-sang-addressables-thay-doi-cong-cu-hay-tu-duy/  
> Ngày đăng: 1 Nov, 2026 • ~21 phút đọc

Khi bắt đầu một dự án Unity mới, hầu như ai trong chúng ta cũng từng trải qua cảm giác cực kỳ thoải mái với hàm `Resources.Load`.

Chỉ cần tạo một thư mục mang tên `Resources`, ném prefab nhân vật, icon vũ khí hay file âm thanh vào đó, rồi ở bất kỳ đoạn script nào, ta gõ một dòng lệnh đồng bộ: `var prefab = Resources.Load<GameObject>("Characters/Hero");` Ngay lập tức, đối tượng xuất hiện trên màn hình trong cùng frame đó. Không cần chờ đợi, không cần cấu hình bundle, không cần quan tâm server CDN. Mọi thứ vận hành trơn tru trong các bản demo nhỏ hay các đợt game jam làm việc với áp lực thời gian tính bằng ngày.

Thế nhưng, khi dự án bước vào giai đoạn sản xuất quy mô lớn với hàng nghìn asset, hàng chục màn chơi và yêu cầu vận hành cập nhật tính năng liên tục (live-ops), chiếc hộp đen `Resources` bắt đầu biến thành một hòn đá tảng ghìm chân cả hệ thống: game mở lên mất hàng chục giây chỉ để nạp bảng chỉ mục, dung lượng file cài đặt phình to vượt trần kho ứng dụng, và mỗi lần sửa một con số trong prefab lại phải build lại toàn bộ gói cài đặt APK hay IPA.

Để giải quyết bài toán đó, Unity mang đến `AssetBundle`, rồi sau này hoàn thiện thành hệ sinh thái `Addressables`. Nhiều anh em khi tiếp cận Addressables thường chỉ xem đây là một bản nâng cấp công cụ đơn thuần: thay vì gõ `Resources.Load`, ta chuyển sang gõ `Addressables.LoadAssetAsync`. Nhưng khi đưa vào vận hành thực tế, hàng loạt hiện tượng khó hiểu xuất hiện: gọi hàm giải phóng rồi mà RAM không giảm, dùng `Destroy` hủy GameObject nhưng bộ nhớ bundle vẫn kẹt cứng, hoặc game thỉnh thoảng khựng hình dữ dội do lạm dụng `WaitForCompletion`.

Addressables không đơn giản là một API mới. Nó đòi hỏi một sự thay đổi hoàn toàn về tư duy kiến trúc: từ nạp tài nguyên đồng bộ với vòng đời ngầm định sang nạp bất đồng bộ với vòng đời kiểm soát tường minh theo cơ chế đếm tham chiếu ([reference counting](https://toanlb.dev/posts/addressables-reference-counting-vi-sao-destroy-khong-giai-phong-ram/)).

---

## Đọc tiếp theo bài toán dự án

- Khi cần xác định **ai sở hữu tài nguyên và lúc nào được giải phóng**, đọc bài về [Reference Counting và vòng đời instance trong Addressables](https://toanlb.dev/posts/addressables-reference-counting-vi-sao-destroy-khong-giai-phong-ram/).
- Nếu **RAM không giảm sau khi đổi scene**, dùng [quy trình truy vết handle và bundle bằng Memory Profiler](https://toanlb.dev/posts/tai-sao-doi-scene-addressables-ram-khong-giai-phong-profiler/).
- Khi chuẩn bị **DLC hoặc cập nhật qua CDN**, xem [cách chia Addressables Group cho hot update](https://toanlb.dev/posts/chia-addressables-group-hot-update-dlc-liveops/).
- Nếu đang cân nhắc **chi phí chuyển đổi cho game mobile**, đọc [khi nào dự án nhỏ cần Addressables](https://toanlb.dev/posts/du-an-mobile-150mb-co-can-addressables-khong/) và [vì sao tách tài nguyên có thể giảm dung lượng bộ cài](https://toanlb.dev/posts/tai-sao-addressables-giup-giam-dung-luong-build-mobile/).

## 1. Ba thế hệ quản lý tài nguyên trong Unity

Để hiểu rõ vì sao kiến trúc hiện đại lại dịch chuyển về Addressables, chúng ta cần nhìn lại bản chất kỹ thuật bên dưới của từng thế hệ giải pháp:

```mermaid
flowchart LR
    subgraph S1["1. Thế hệ Resources"]
        direction TB
        R1["Đóng gói cứng vào Build"]
        R2["Nạp đồng bộ khóa luồng"]
        R3["Dựng Index lúc mở game"]
        R1 --> R2 --> R3
    end

    subgraph S2["2. Thế hệ AssetBundle"]
        direction TB
        A1["Tách rời dữ liệu khỏi mã"]
        A2["Tải từ CDN từ xa"]
        A3["Tự quản lý Dependency thủ công"]
        A1 --> A2 --> A3
    end

    subgraph S3["3. Thế hệ Addressables"]
        direction TB
        D1["Trừu tượng hóa qua Địa chỉ"]
        D2["Tự động hóa Dependency"]
        D3["Reference Counting theo Bundle"]
        D1 --> D2 --> D3
    end

    S1 -->|"Tách dữ liệu"| S2
    S2 -->|"Trừu tượng hóa"| S3
```

### Thế hệ 1: Resources và chiếc hộp đen đóng kín

Về bản chất cơ chế của Unity Engine, toàn bộ asset nằm trong bất kỳ thư mục nào có tên `Resources` sẽ được gom lại và đóng gói vào một hoặc nhiều file lưu trữ nhị phân mang tên `resources.assets` bên trong bản build cài đặt.

Cách tiếp cận này để lại ba điểm nghẽn kỹ thuật nghiêm trọng khi dự án phình to:

1. **Khởi động game bị nghẽn (Startup Hitch):** Khi ứng dụng Unity vừa khởi chạy, engine bắt buộc phải đọc và dựng toàn bộ bảng chỉ mục tìm kiếm (lookup index tree) của tất cả asset có trong `Resources` vào bộ nhớ trước khi Scene đầu tiên hay màn hình Splash Screen được hiển thị. Càng nhiều file trong Resources, thời gian mở game càng kéo dài một cách vô ích.
2. **Phình to dung lượng cài đặt (Build Bloating):** Mọi file đặt trong `Resources`, dù không còn bất kỳ Scene hay script nào tham chiếu tới, vẫn bị đóng gói 100% vào bộ cài đặt của người chơi. Điều này tước bỏ hoàn toàn cơ hội tối ưu kích thước ban đầu để người chơi tải nhanh trên kho ứng dụng.
3. **Cứng nhắc tuyệt đối với Live-ops:** Mọi tài nguyên trong `Resources` bị hàn chết vào file thực thi. Muốn sửa một lỗi hiển thị hình ảnh nhỏ hay cập nhật balance của vũ khí, đội ngũ phát triển buộc phải biên dịch lại toàn bộ ứng dụng và gửi duyệt lại từ đầu lên App Store hoặc Google Play.

### Thế hệ 2: AssetBundle - Tách rời dữ liệu nhưng gánh nặng đè lên lập trình viên

Unity giới thiệu `AssetBundle` như một bước tiến lớn nhằm bẻ gãy sự ràng buộc giữa dữ liệu tài nguyên và file thực thi nhị phân. Dữ liệu được nén thành các archive độc lập (định dạng LZ4 hoặc LZMA), lưu trữ trên máy chủ CDN và tải về thiết bị khi cần.

Tuy nhiên, việc sử dụng AssetBundle nguyên bản đặt toàn bộ gánh nặng quản lý kỹ thuật lên vai người lập trình:

- **Cây phụ thuộc thủ công (Dependency Hell):** Nếu Prefab nhân vật trong `Bundle A` sử dụng chung một Material nằm trong `Bundle B`, mã nguồn của chúng ta bắt buộc phải nạp `Bundle B` lên bộ nhớ trước khi nạp Prefab từ `Bundle A`. Nếu nạp sai thứ tự hoặc quên nạp phụ thuộc, đối tượng hiển thị sẽ bị mất liên kết hoặc biến thành khối màu tím do shader bị lỗi.
- **Nhân bản tài nguyên âm thầm (Duplicated Assets):** Nếu hai bundle cùng tham chiếu đến một asset (ví dụ một file Texture dùng chung) mà asset đó không được quy định rõ ràng vào một bundle riêng, trình đóng gói của Unity sẽ sao chép toàn bộ Texture đó vào cả hai bundle. Khi người chơi nạp đồng thời cả hai bundle, file ảnh đó bị nhân đôi dung lượng tải qua mạng và nhân đôi dung lượng chiếm dụng trên Native RAM.
- **Tiến thoái lưỡng nan khi dỡ bỏ (The Unload Dilemma):** Lập trình viên phải đứng trước lựa chọn đầy rủi ro giữa hai hàm:
  - `bundle.Unload(false)`: Chỉ dỡ bỏ file header của bundle, giữ lại các asset đã sinh ra trên RAM. Nhưng lúc này các asset bị mồ côi (orphaned), mất liên kết nguồn. Nếu lần sau bundle được nạp lại, Unity sẽ tạo ra một bản sao mới của chính các asset đó trên RAM, gây rò rỉ bộ nhớ.
  - `bundle.Unload(true)`: Dỡ bỏ triệt để cả bundle lẫn toàn bộ asset đã nạp từ nó. Nếu một Scene hay một GameObject nào đó vẫn đang dùng dở một Sprite hay Material từ bundle này, nó sẽ lập tức bị Missing Reference hoặc crash render ngay trong lúc người chơi đang trải nghiệm.

### Thế hệ 3: Addressables - Tầng trừu tượng hóa địa chỉ và tự động hóa vòng đời

Addressables ra đời không phải để thay thế bản chất của AssetBundle, mà đóng vai trò là một framework cấp cao chạy trên nền tảng AssetBundle. Nó giải quyết triệt để các bài toán nhức nhối của thế hệ trước:

- **Tách rời Địa chỉ khỏi Vị trí vật lý:** Code gameplay không còn cần biết một asset đang nằm ở `StreamingAssets`, trong bộ nhớ đệm nội bộ (Local Cache), hay trên máy chủ CDN đám mây. Mọi truy vấn đều thông qua một chuỗi định danh duy nhất (Address) hoặc một đối tượng kiểu `AssetReference`.
- **Tự động phân giải cây phụ thuộc:** Hệ thống tự động tra cứu file danh mục (`catalog.json`) để biết asset cần nạp phụ thuộc vào những bundle nào, tự động tải và nạp các bundle đó theo đúng thứ tự mà không cần lập trình viên can thiệp thủ công.
- **Quản lý vòng đời dựa trên Reference Counting:** Tự động theo dõi số lượng nơi đang sử dụng tài nguyên để quyết định thời điểm dỡ bỏ an toàn.

---

## 2. Bản chất Reference Counting: Hai cạm bẫy neo giữ bộ nhớ

Một trong những hiểu lầm phổ biến nhất khi anh em chuyển sang Addressables là suy nghĩ: *“Khi mình gọi `Addressables.Release(handle)` cho một asset, vùng nhớ RAM của asset đó sẽ lập tức được trả lại cho hệ thống”*.

Thực tế bên dưới của Unity Engine không vận hành đơn giản như vậy.

### Cạm bẫy 1: RefCount của Asset về 0 nhưng RAM Bundle không giảm

Về mặt Native C++ Core của Unity Engine, hàm cấp thấp `Resources.UnloadAsset(Object assetToUnload)` hoàn toàn có khả năng dỡ một asset đơn lẻ (như Texture2D, Mesh, AudioClip) ra khỏi bộ nhớ. Tuy nhiên, **trong kiến trúc của Addressables Provider**, hệ thống cố tình quản lý vòng đời tài nguyên theo cấp độ toàn bộ gói AssetBundle chứ không gọi hàm dỡ lẻ cho từng asset con, nhằm bảo toàn tuyệt đối tính toàn vẹn của đồ thị phụ thuộc (dependency graph).

Chính vì vậy, Addressables chỉ thực sự giải phóng AssetBundle khỏi Native RAM (thông qua lệnh `AssetBundle.Unload(true)`) khi và chỉ khi **tổng biến đếm tham chiếu (ReferenceCount) của toàn bộ các asset nằm trong bundle đó đồng loạt giảm về 0**.

```mermaid
flowchart LR
    subgraph BUNDLE["AssetBundle: dungeon_pack.bundle"]
        direction TB
        A1["Asset 1: BossMesh (45MB)\nHandle: Đã Release (RefCount = 0)"]
        A2["Asset 2: FootstepSfx (120KB)\nHandle: Đang dùng (RefCount = 1)"]
        SUM["Tổng RefCount của Bundle = 1\n(Bundle vẫn đang Active)"]
        A1 --> SUM
        A2 --> SUM
    end

    RAM["Native RAM\nVẫn neo giữ trọn vẹn ~45.1MB\nKhông thể giải phóng một phần!"]

    SUM -->|"Neo giữ"| RAM
```

Hãy hình dung một tình huống thực tế trong một game nhập vai:

- Chúng ta cấu hình một Addressable Group với chế độ đóng gói mặc định (`Bundle Mode: Pack Together`).
- Trong Group này chứa: một mô hình Boss 3D độ chi tiết cao nặng 45MB và một file âm thanh tiếng bước chân nhẹ 120KB.
- Khi trận đấu Boss kết thúc, màn chơi chuyển cảnh. Hệ thống gameplay gọi `Addressables.Release` cho mô hình Boss. RefCount của mô hình Boss lúc này đã về 0.
- Tuy nhiên, hệ thống âm thanh nền (Audio Manager) vẫn đang giữ handle của file âm thanh tiếng bước chân để phát trong các màn kế tiếp.
- Hậu quả: Vì RefCount của bundle `dungeon_pack` vẫn còn bằng 1 (do file âm thanh đang giữ), **toàn bộ 45MB của con Boss vẫn tiếp tục nằm lì trên Native RAM**!

 Important

Trong Addressables, chiến lược phân chia Group và cấu hình Bundle Mode (`Pack Together`, `Pack Separately`, `Pack Together By Label`) là yếu tố quyết định ranh giới bộ nhớ, chứ không chỉ đơn thuần là việc gọi lệnh `Release`. Quy tắc vàng: **Chỉ gom các asset có cùng vòng đời sử dụng (nạp cùng lúc, dỡ cùng lúc) vào chung một Bundle**.

### Cạm bẫy 2: Thói quen gọi Object.Destroy thay vì Addressables.ReleaseInstance

Đây là cái bẫy kinh điển nhất của những lập trình viên chuyển từ `Resources.Load` sang Addressables:

- Khi sinh ra một GameObject bằng `Addressables.InstantiateAsync`, Addressables sẽ tự động tạo một handle ngầm và tăng RefCount của Prefab cũng như Bundle chứa nó lên 1.
- Khi không cần dùng nữa, nhiều anh em theo thói quen cũ gọi ngay: `Destroy(weaponInstance);`
- **Hậu quả kỹ thuật:** Đối tượng GameObject bị dỡ khỏi Scene Hierarchy, nhưng hệ thống đếm tham chiếu của Addressables **hoàn toàn không nhận được tín hiệu nào**. Biến đếm RefCount vẫn giữ nguyên giá trị cũ. Hậu quả là AssetBundle chứa Prefab vũ khí đó sẽ bị khóa cứng vĩnh viễn trên RAM, tạo thành một ổ memory leak âm thầm không thể cứu vãn.
- **Cách làm chuẩn mực:** Bắt buộc phải thu hồi instance thông qua API của Addressables: `Addressables.ReleaseInstance(weaponInstance);` Lệnh này sẽ vừa thực hiện `Object.Destroy` đối với GameObject trên Scene, vừa giảm chính xác RefCount nội bộ của Addressables.

---

## 3. Cạm bẫy WaitForCompletion và bài toán chuyển dịch Async

Khi chuyển đổi một dự án lớn từ `Resources` sang `Addressables`, rào cản tâm lý lớn nhất của đội ngũ phát triển là việc xử lý tính bất đồng bộ. Code cũ vốn quen chạy tuần tự:

```text
var sword = Resources.Load<GameObject>("Weapons/FireSword");
Equip(sword);
```

Để tránh phải viết lại kiến trúc sang dạng `async/await` hay callback, nhiều anh em sử dụng giải pháp tình thế được Addressables cung cấp sẵn:

```text
var handle = Addressables.LoadAssetAsync<GameObject>("Weapons/FireSword");
var sword = handle.WaitForCompletion();
Equip(sword);
```

Hàm `WaitForCompletion()` thoạt nhìn giống như một lối tắt tiện lợi giúp đưa Addressables trở lại cảm giác đồng bộ quen thuộc của Resources. Nhưng cái giá kỹ thuật phải trả là cực kỳ đắt đỏ.

### 1. Khóa cứng Main Thread gây giật lag (Main Thread Hitch)

Hàm `WaitForCompletion()` ép luồng chính của Unity phải dừng lại để chờ đợi toàn bộ chuỗi tác vụ I/O đọc đĩa, tải dữ liệu và giải nén nhị phân. Trên các thiết bị di động tầm trung, thao tác này sẽ gây tụt FPS đột ngột từ 60 xuống 0 trong vài frame, tạo cảm giác giật khựng rõ rệt cho người chơi.

### 2. Kéo theo cả hàng đợi tác vụ (Queue Flushing Hazard)

Bên dưới tầng C++ Engine, cơ chế nạp bất đồng bộ của Unity hoạt động theo hàng đợi tuần tự. Khi chúng ta kích hoạt `WaitForCompletion()` trên một handle cụ thể, engine không chỉ ép một mình handle đó hoàn thành, mà nó sẽ **ép toàn bộ các tác vụ nạp bất đồng bộ đang nằm trong hàng đợi của hệ thống phải hoàn tất ngay lập tức**.

Anh em nghĩ rằng mình chỉ đang ép nạp đồng bộ một icon vũ khí 20KB, nhưng nếu trước đó hệ thống đang nạp ngầm một texture màn chơi nặng 50MB, toàn bộ 50MB đó sẽ bị kéo vào luồng chính để xử lý đồng bộ ngay tại thời điểm đó, khiến game đứng hình hoàn toàn trong cả giây đồng hồ.

### 3. Đổ vỡ trên nền tảng WebGL

Nền tảng WebGL vận hành trên môi trường trình duyệt đơn luồng của JavaScript và hoàn toàn không hỗ trợ các cơ chế khóa luồng (thread blocking). Nếu mã nguồn gọi `WaitForCompletion()` trên bản build WebGL, Unity sẽ lập tức ném ra ngoại lệ runtime và làm gián đoạn trò chơi.

### 4. Ràng buộc an toàn: Vòng đời Async và CancellationToken

Khi chuyển sang async thuần, một rủi ro mới xuất hiện: **Zombie Continuation**. Nếu người chơi chuyển màn hoặc nhân vật bị tiêu diệt trong lúc lệnh `Addressables.InstantiateAsync` đang nạp dở, khi tác vụ hoàn tất sau đó vài giây, mã nguồn sẽ tiếp tục thực thi và cố truy cập vào một `MonoBehaviour` đã bị tiêu hủy (`MissingReferenceException`), hoặc sinh ra một GameObject “mồ côi” trôi nổi giữa Scene mới.

Do đó, toàn bộ các hàm async trong Unity cần được liên kết với `destroyCancellationToken` (được Unity 2022.2+ và Unity 6 hỗ trợ trực tiếp trên `MonoBehaviour`) để tự động hủy tác vụ nếu đối tượng bị tiêu hủy trước khi tải xong.

---

## 4. Code minh họa: Từ MonoBehaviour Production đến Bộ mô phỏng Reference Counting

Để làm chủ Addressables, chúng ta cần nhìn thấy cả hai mặt của vấn đề: Cách triển khai chuẩn mực trong một script `MonoBehaviour` thực tế của dự án, và cách cơ chế đếm tham chiếu vận hành bên dưới thông qua một bộ mô phỏng Pure C# có thể kiểm chứng bằng Unit Test.

### Code mẫu Production: Quản lý nạp vũ khí an toàn với Addressables

Trong dự án Action RPG chạy ở 60 FPS, dưới đây là cách bóc tách một loader trang bị vũ khí sử dụng `Addressables.InstantiateAsync`, xử lý thu hồi bằng `ReleaseInstance`, và bảo vệ vòng đời bằng `destroyCancellationToken`:

```csharp
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

public class AddressableEquipmentLoader : MonoBehaviour
{
    [SerializeField] private AssetReferenceGameObject _weaponReference;
    private GameObject _currentWeaponInstance;
    private AsyncOperationHandle<GameObject> _inFlightLoadHandle;

    public async Task<bool> EquipWeaponAsync(AssetReferenceGameObject newWeaponRef, CancellationToken cancellationToken)
    {
        if (newWeaponRef == null || !newWeaponRef.RuntimeKeyIsValid())
        {
            Debug.LogWarning("AssetReference vũ khí không hợp lệ.");
            return false;
        }

        // 1. Dọn dẹp vũ khí cũ đúng chuẩn Addressables trước khi nạp vũ khí mới
        ReleaseCurrentWeapon();

        // 2. Kích hoạt nạp bất đồng bộ không khóa Main Thread
        _weaponReference = newWeaponRef;
        _inFlightLoadHandle = Addressables.InstantiateAsync(newWeaponRef, transform);

        try
        {
            // Chờ tác vụ hoàn thành kết hợp kiểm tra hủy bỏ nếu GameObject bị Destroy giữa chừng
            var instance = await _inFlightLoadHandle.Task;

            if (cancellationToken.IsCancellationRequested)
            {
                // Nếu nhân vật bị hủy trong lúc đang nạp, lập tức giải phóng instance vừa sinh
                Addressables.ReleaseInstance(instance);
                return false;
            }

            _currentWeaponInstance = instance;
            return true;
        }
        catch (System.Exception ex)
        {
            Debug.LogError($"Lỗi nạp vũ khí Addressables: {ex.Message}");
            return false;
        }
    }

    public void ReleaseCurrentWeapon()
    {
        if (_currentWeaponInstance != null)
        {
            // BẮT BUỘC: Dùng ReleaseInstance để giảm RefCount của Bundle trong Addressables
            Addressables.ReleaseInstance(_currentWeaponInstance);
            _currentWeaponInstance = null;
        }
    }

    private void OnDestroy()
    {
        // Đảm bảo thu hồi tài nguyên sạch sẽ khi đối tượng rời khỏi Scene
        ReleaseCurrentWeapon();
    }
}
```

### Bộ mô phỏng Pure C#: Giải phẫu cơ chế Reference Counting và giải phóng Bundle

 Note

Khối code dưới đây là mô hình mô phỏng kiến trúc bằng Pure C# do mình tự viết nhằm bóc tách rành mạch cơ chế đếm tham chiếu và chứng minh vì sao Bundle vẫn bị neo giữ RAM khi còn asset hoạt động. Đây không phải API nguyên bản của package Addressables, mà là công cụ kiểm chứng tư duy kiến trúc độc lập qua Unit Test.

Cấu trúc mô phỏng gồm có:

- `AssetBundleContainer`: Đại diện cho một file AssetBundle nén, theo dõi danh sách asset bên trong và quản lý biến đếm `ReferenceCount`.
- `AssetHandle<T>`: Đại diện cho chiếc vé ủy quyền nạp asset giao cho gameplay. Cung cấp hàm `Release()` an toàn và có cơ chế phòng vệ chống lỗi double release.
- `AssetLifecycleManager`: Đóng vai trò bộ điều phối trung tâm, tra cứu catalog, cấp phát asset và dọn dẹp sạch cache khi bundle bị dỡ hoàn toàn khỏi RAM.

```csharp
public record AssetCatalogItem(string Address, string BundleName, int SizeBytes);

public class NativeAssetWrapper
{
    public string AssetName { get; }
    public int SizeBytes { get; }

    public NativeAssetWrapper(string assetName, int sizeBytes)
    {
        AssetName = assetName;
        SizeBytes = sizeBytes;
    }
}

public class AssetBundleContainer
{
    public string BundleName { get; }
    public int ReferenceCount { get; private set; }
    public bool IsLoadedInMemory { get; private set; }
    private readonly HashSet<string> _containedAddresses;

    public AssetBundleContainer(string bundleName, IEnumerable<string> addresses)
    {
        BundleName = bundleName;
        _containedAddresses = new HashSet<string>(addresses);
        ReferenceCount = 0;
        IsLoadedInMemory = false;
    }

    public void AddAddress(string address) => _containedAddresses.Add(address);
    public bool ContainsAddress(string address) => _containedAddresses.Contains(address);

    public void Retain()
    {
        ReferenceCount++;
        IsLoadedInMemory = true;
    }

    public void Release()
    {
        if (ReferenceCount <= 0)
        {
            throw new InvalidOperationException($"Bundle '{BundleName}' đã có ReferenceCount bằng 0, không thể giải phóng tiếp.");
        }

        ReferenceCount--;
        if (ReferenceCount == 0)
        {
            // Khi toàn bộ asset trong bundle được giải phóng, bundle mới được dỡ khỏi Native RAM
            IsLoadedInMemory = false;
        }
    }
}

public class AssetHandle<T> : IDisposable where T : class
{
    private readonly Action _onRelease;
    public T Result { get; }
    public string Address { get; }
    public bool IsValid { get; private set; }

    public AssetHandle(T result, string address, Action onRelease)
    {
        Result = result;
        Address = address;
        _onRelease = onRelease;
        IsValid = true;
    }

    public void Release()
    {
        if (!IsValid)
        {
            throw new InvalidOperationException($"Handle cho asset '{Address}' đã được giải phóng trước đó. Tránh double release.");
        }

        IsValid = false;
        _onRelease?.Invoke();
    }

    public void Dispose()
    {
        if (IsValid)
        {
            Release();
        }
    }
}

public class AssetLifecycleManager
{
    private readonly Dictionary<string, AssetCatalogItem> _catalog = new();
    private readonly Dictionary<string, AssetBundleContainer> _bundles = new();
    private readonly Dictionary<string, NativeAssetWrapper> _assetInstances = new();

    public int TotalLoadedBundlesCount
    {
        get
        {
            int count = 0;
            foreach (var b in _bundles.Values)
            {
                if (b.IsLoadedInMemory) count++;
            }
            return count;
        }
    }

    public void RegisterAsset(string address, string bundleName, int sizeBytes)
    {
        _catalog[address] = new AssetCatalogItem(address, bundleName, sizeBytes);

        if (!_bundles.TryGetValue(bundleName, out var container))
        {
            container = new AssetBundleContainer(bundleName, new[] { address });
            _bundles[bundleName] = container;
        }
        else
        {
            container.AddAddress(address);
        }
    }

    public Task<AssetHandle<NativeAssetWrapper>> LoadAssetAsync(string address)
    {
        if (!_catalog.TryGetValue(address, out var metadata))
        {
            return Task.FromException<AssetHandle<NativeAssetWrapper>>(
                new KeyNotFoundException($"Không tìm thấy địa chỉ asset trong Catalog: {address}")
            );
        }

        var bundle = _bundles[metadata.BundleName];
        bundle.Retain();

        if (!_assetInstances.TryGetValue(address, out var asset))
        {
            asset = new NativeAssetWrapper(address, metadata.SizeBytes);
            _assetInstances[address] = asset;
        }

        var handle = new AssetHandle<NativeAssetWrapper>(
            asset,
            address,
            onRelease: () =>
            {
                bundle.Release();
                // Dọn dẹp cache instance khi bundle được dỡ sạch khỏi RAM để tránh rò rỉ bộ nhớ
                if (!bundle.IsLoadedInMemory)
                {
                    _assetInstances.Remove(address);
                }
            }
        );

        return Task.FromResult(handle);
    }

    public AssetBundleContainer GetBundleStatus(string bundleName)
    {
        return _bundles[bundleName];
    }
}

[TestFixture]
public class AssetLifecycleManagerTests
{
    private AssetLifecycleManager _manager;

    [SetUp]
    public void SetUp()
    {
        _manager = new AssetLifecycleManager();
        // Cấu hình bundle hero_pack chứa cả HeroMesh lẫn HeroSword
        _manager.RegisterAsset("Characters/HeroMesh", "hero_pack", 20 * 1024 * 1024);
        _manager.RegisterAsset("Weapons/HeroSword", "hero_pack", 5 * 1024 * 1024);

        // Cấu hình bundle audio_pack độc lập
        _manager.RegisterAsset("Audio/SlashSfx", "audio_pack", 100 * 1024);
    }

    [Test]
    public async Task LoadAssetAsync_ValidAddress_IncrementsBundleRefCountAndLoadsAsset()
    {
        var handle = await _manager.LoadAssetAsync("Characters/HeroMesh");

        Assert.IsNotNull(handle.Result);
        Assert.AreEqual("Characters/HeroMesh", handle.Result.AssetName);
        Assert.IsTrue(handle.IsValid);

        var bundle = _manager.GetBundleStatus("hero_pack");
        Assert.AreEqual(1, bundle.ReferenceCount);
        Assert.IsTrue(bundle.IsLoadedInMemory);
        Assert.AreEqual(1, _manager.TotalLoadedBundlesCount);

        handle.Release();
        Assert.IsFalse(handle.IsValid);
        Assert.AreEqual(0, bundle.ReferenceCount);
        Assert.IsFalse(bundle.IsLoadedInMemory);
        Assert.AreEqual(0, _manager.TotalLoadedBundlesCount);
    }

    [Test]
    public async Task Release_WhenOtherAssetInSameBundleStillActive_BundleRemainsInMemory()
    {
        var heroHandle = await _manager.LoadAssetAsync("Characters/HeroMesh");
        var swordHandle = await _manager.LoadAssetAsync("Weapons/HeroSword");

        var bundle = _manager.GetBundleStatus("hero_pack");
        Assert.AreEqual(2, bundle.ReferenceCount);
        Assert.IsTrue(bundle.IsLoadedInMemory);

        // Minh chứng cho bẫy neo giữ: Giải phóng HeroMesh thì bundle hero_pack vẫn chưa thể dỡ bỏ
        heroHandle.Release();
        Assert.AreEqual(1, bundle.ReferenceCount);
        Assert.IsTrue(bundle.IsLoadedInMemory, "Bundle phải tiếp tục nằm trên RAM chừng nào còn asset thứ hai đang hoạt động.");
        Assert.AreEqual(1, _manager.TotalLoadedBundlesCount);

        // Giải phóng HeroSword: Khi toàn bộ asset trong bundle về 0, Bundle mới được dỡ bỏ hoàn toàn
        swordHandle.Release();
        Assert.AreEqual(0, bundle.ReferenceCount);
        Assert.IsFalse(bundle.IsLoadedInMemory, "Bundle phải được giải phóng hoàn toàn khỏi RAM khi không còn ai dùng.");
        Assert.AreEqual(0, _manager.TotalLoadedBundlesCount);
    }

    [Test]
    public async Task Release_AlreadyReleasedHandle_ThrowsInvalidOperationException()
    {
        var handle = await _manager.LoadAssetAsync("Characters/HeroMesh");
        handle.Release();

        // Kiểm tra cơ chế phòng vệ chống lỗi double release
        Assert.Throws<InvalidOperationException>(() =>
        {
            handle.Release();
        });
    }

    [Test]
    public void LoadAssetAsync_InvalidAddress_ThrowsKeyNotFoundException()
    {
        Assert.ThrowsAsync<KeyNotFoundException>(async () =>
        {
            await _manager.LoadAssetAsync("Invalid/NonExistentAsset");
        });
    }
}
```

---

## 5. Bảng so sánh Trade-off giữa ba giải pháp

Trong kỹ thuật làm game, không có giải pháp nào là chìa khóa vạn năng cho mọi quy mô dự án. Dưới đây là bảng phân tích được - mất giữa ba thế hệ quản lý tài nguyên:

| Tiêu chí kỹ thuật | Resources | AssetBundle thuần | Addressables |
| --- | --- | --- | --- |
| **Thời gian mở game (Startup Time)** | Chậm dần theo số lượng asset do phải dựng Index Tree | Nhanh, chỉ nạp manifest nếu cần thiết | Nhanh, tra cứu danh mục qua catalog nhẹ |
| **Kích thước bộ cài (Initial Build Size)** | Nặng nhất, đóng gói cứng 100% asset vào ứng dụng | Tối ưu tốt, đưa phần lớn dữ liệu lên máy chủ CDN | Tối ưu xuất sắc, cấu hình Local hoặc Remote linh hoạt |
| **Cập nhật Live-ops & Vá lỗi từ xa** | Không hỗ trợ, phải build lại toàn bộ APK/IPA | Tốt, nhưng phải tự build và quản lý hash bundle | Xuất sắc, hỗ trợ cơ chế Content Update tự động |
| **Kiểm soát Dependency & Trùng lặp** | Engine tự liên kết ngầm, không kiểm soát được | Thủ công hoàn toàn, dễ dính trùng lặp asset làm tăng RAM | Tự động hóa qua Catalog và Analyze Tool |
| **Mức độ kiểm soát ranh giới RAM** | Kém, phụ thuộc vào UnloadUnusedAssets gây khựng | Tùy biến sâu qua Unload(true/false) nhưng rất dễ lỗi | Tự động qua Reference Counting, kiểm soát theo Bundle |
| **Thu hồi đối tượng sinh ra** | Gọi Destroy thông thường | Gọi Destroy kết hợp Unload | Bắt buộc dùng ReleaseInstance, cấm gọi Destroy lẻ |
| **Độ phức tạp trong lập trình** | Rất thấp, gọi đồng bộ 1 dòng lệnh | Rất cao, phải tự viết AssetBundle Manager | Trung bình, đòi hỏi tư duy async và hiểu về Group |
| **Tương thích WebGL** | Tốt nếu dung lượng nhỏ | Tốt nếu dùng UnityWebRequestAssetBundle | Tốt nếu chạy async thuần, cấm dùng WaitForCompletion |

---

## 6. Đúc kết thực tế khi vận hành dự án

Từ những trải nghiệm làm game thực tế và xử lý các vấn đề hiệu năng trên môi trường production, mình rút ra một số nguyên tắc then chốt khi tiếp cận Addressables:

- **Đừng loại bỏ Resources một cách cực đoan:** Nếu anh em chỉ làm prototype cho kịp tiến độ 1 tuần, làm game jam, hoặc cần lưu trữ vài file cấu hình văn bản nhỏ không bao giờ thay đổi, việc sử dụng Resources hoặc kéo trực tiếp vào trường Inspector của MonoBehaviour vẫn là cách làm nhanh gọn và thực dụng nhất.
- **Tư duy thiết kế Async-first cho toàn bộ hệ thống:** Khi đã xác định dùng Addressables, hãy thiết kế kiến trúc game theo hướng chấp nhận độ trễ nạp dữ liệu. Giao diện UI cần có placeholder hoặc loading indicator, hệ thống âm thanh cần chuẩn bị sẵn audio clip trước khi sự kiện kích hoạt, và tuyệt đối không dùng `WaitForCompletion` như một lối tắt lười biếng.
- **Chiến lược chia Group quan trọng hơn việc gọi API:** Hãy luôn đặt câu hỏi: *“Asset này sẽ tồn tại bao lâu và chết cùng với ai?”*. Những asset thường trực như UI chung, Font chữ, Audio SFX cơ bản nên nằm trong các Group riêng biệt. Các asset độc bản dùng trong màn chơi ngắn (như Boss, bối cảnh một map) phải được tách thành bundle riêng để khi dỡ bỏ, toàn bộ dung lượng RAM thực sự được trả về cho thiết bị.
- **Tận dụng Addressables Analyze Rules:** Trước khi đóng gói bản phát hành thương mại, hãy luôn mở cửa sổ `Addressables Analyze` trong Unity Editor để quét toàn bộ các trường hợp trùng lặp asset giữa các Group (`Check Duplicate Bundle Dependencies`). Đây là cách đơn giản nhất để cứu dự án khỏi việc lãng phí hàng trăm megabyte RAM và băng thông CDN một cách vô hình.
