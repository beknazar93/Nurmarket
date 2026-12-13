package kg.nurcrm.nurmarket

import android.Manifest
import android.app.Activity
import android.content.Context
import android.content.pm.PackageManager
import android.graphics.ImageFormat
import android.hardware.Camera
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.os.Looper
import android.os.SystemClock
import android.util.Log
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.ViewGroup
import com.google.mlkit.vision.barcode.BarcodeScanner
import com.google.mlkit.vision.barcode.BarcodeScannerOptions
import com.google.mlkit.vision.barcode.BarcodeScanning
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.common.InputImage
import io.flutter.view.TextureRegistry
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executor
import java.util.concurrent.TimeUnit

// 2026-12-13 (владелец: «Скан sunmi не работает»): у Sunmi T2 Mini окно SCAN — не аппаратный сканер, а USB-камера (UVC, «SunmiUsbCamera», Camera1 HAL),
// рассылку кодов терминал сам не шлёт. Здесь камера работает как постоянный сканер: Camera1 в своём потоке, предпросмотр в SurfaceTexture без показа
// (или в текстуру Flutter на экране проверки), кадры 640×480 без копирования (буферы переиспользуются), разбор ML Kit (встроенная модель — без интернета
// и сервисов Google, та же библиотека, что у mobile_scanner) не чаще ~7 раз в секунду, один кадр за раз, остальные пропускаются.
// В Dart уходит только строка кода и формат (правила «два кадра / повтор после паузы» — lib/core/hw/camera_scan_rules.dart); картинки через канал не ходят.
// Камера открыта только пока: включено + Dart просит (экран продажи) + нет «паузы» (экран, которому нужна камера) + приложение на переднем плане
// + выдано разрешение. Сбой/отключение USB — тихое переоткрытие с паузой. Яркость экрана и параметры экспозиции не трогаются.
class SunmiCameraScanner(
    private val context: Context,
    private val textures: TextureRegistry,
    /// Код прочитан в кадре (главный поток). Подтверждение двумя кадрами и повторы решает Dart.
    private val onRead: (code: String, format: Int) -> Unit,
) {
    private val thread = HandlerThread("sunmi-cam").apply { start() }
    private val h = Handler(thread.looper)
    private val main = Handler(Looper.getMainLooper())
    private val exec = Executor { h.post(it) }

    // --- что нужно (ставится из любого потока, читает поток камеры)
    @Volatile private var wanted = false
    @Volatile private var held = false
    @Volatile private var foreground = false
    @Volatile private var cameraIdWanted = -1
    @Volatile private var mirror = false

    // --- состояние камеры (только поток камеры)
    private var camera: Camera? = null
    private var openedId = -1
    private var width = 0
    private var height = 0
    private var sink: GlPreviewSink? = null
    // 2026-12-13 (T2 Mini: открывается, но кадров нет). По журналу терминала штатный сканер Sunmi берёт кадр 320×240 и показывает его
    // в настоящем окне, а на 640×480 камера молчит. Способы по очереди, сработавший остаётся:
    // 0 — 320×240 без показа, 1 — 320×240 в окошко 2×2 точки, 2 — 640×480 в окошко, 3 — 640×480 без показа.
    private var way = 0
    private var gotFrame = false
    private var window: SurfaceView? = null // только главный поток
    private var preview: TextureRegistry.SurfaceTextureEntry? = null
    private var scanner: BarcodeScanner? = null
    private var flipBuf: ByteArray? = null
    private var gen = 0
    private var decoding = false
    private var lastDecodeAt = 0L
    private var lastFrameAt = 0L
    private var retryAt = 0L
    private var retryDelay = RETRY_MIN_MS
    private var tickPosted = false

    // --- для экрана проверки
    @Volatile private var state = "off"
    @Volatile private var detail = ""
    @Volatile private var lastCode = ""
    @Volatile private var lastFormat = 0
    @Volatile private var lastCodeAt = 0L
    @Volatile private var camFps = 0.0
    @Volatile private var decFps = 0.0
    @Volatile private var previewW = 0
    @Volatile private var previewH = 0
    @Volatile private var reconnects = 0
    private var winStart = 0L
    private var winCam = 0
    private var winDec = 0

    // ------------------------------------------------------------------ управление (любой поток)

    fun start(cameraId: Int, mirror: Boolean) {
        val reopen = wanted && cameraId != cameraIdWanted
        cameraIdWanted = cameraId
        this.mirror = mirror
        wanted = true
        h.post { if (reopen) closeCamera("off"); sync() }
    }

    fun stop() {
        wanted = false
        h.post { sync() }
    }

    fun hold(on: Boolean) {
        held = on
        h.post { sync() }
    }

    fun setForeground(on: Boolean) {
        foreground = on
        h.post { sync() }
    }

    fun permissionGranted(): Boolean =
        Build.VERSION.SDK_INT < Build.VERSION_CODES.M || context.checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED

    fun permissionChanged() {
        h.post { retryAt = 0L; sync() }
    }

    fun release() {
        wanted = false
        h.post {
            closeCamera("off")
            try {
                scanner?.close()
            } catch (_: Exception) {
            }
            scanner = null
            thread.quitSafely()
        }
    }

    /// Список камер: номер и сторона (BACK/FRONT; у USB-камеры Camera1 «внешней» стороны нет).
    fun cameras(): List<Map<String, Any?>> = try {
        (0 until Camera.getNumberOfCameras()).map { i ->
            val info = Camera.CameraInfo()
            Camera.getCameraInfo(i, info)
            mapOf("id" to i, "facing" to if (info.facing == Camera.CameraInfo.CAMERA_FACING_FRONT) "front" else "back", "orientation" to info.orientation)
        }
    } catch (_: Exception) {
        emptyList()
    }

    fun status(): Map<String, Any?> = mapOf(
        "state" to state,
        "detail" to detail,
        "permission" to permissionGranted(),
        "wanted" to wanted,
        "held" to held,
        "foreground" to foreground,
        "cameraId" to openedId,
        "width" to previewW,
        "height" to previewH,
        "camFps" to camFps,
        "decodeFps" to decFps,
        "lastCode" to lastCode,
        "lastFormat" to lastFormat,
        "lastAgoMs" to (if (lastCodeAt == 0L) -1L else SystemClock.elapsedRealtime() - lastCodeAt),
        "reconnects" to reconnects,
        "way" to way,
        "gotFrame" to gotFrame,
        "sdk" to Build.VERSION.SDK_INT,
        "model" to (Build.MODEL ?: ""),
    )

    /// Живая картинка для экрана проверки: текстура Flutter (кадры в Dart не копируются). Создаётся в главном потоке.
    fun attachPreview(): Long {
        val entry = textures.createSurfaceTexture()
        h.post {
            val old = preview
            preview = entry
            bindPreview()
            if (old != null) main.post { old.release() }
        }
        return entry.id()
    }

    fun detachPreview() {
        h.post {
            val old = preview
            preview = null
            bindPreview()
            if (old != null) main.post { old.release() }
        }
    }

    // ------------------------------------------------------------------ поток камеры

    private fun desired(): Boolean = wanted && !held && foreground

    private fun sync() {
        if (!desired()) {
            if (camera != null) closeCamera("off") else if (state != "off") setState("off", "")
            return
        }
        if (camera == null) {
            val now = SystemClock.elapsedRealtime()
            if (now >= retryAt) openCamera()
        }
        scheduleTick()
    }

    /// Раз в 2 секунды, пока камера нужна: сторожевой таймер (нет кадров — переоткрыть) и повтор после сбоя.
    private fun scheduleTick() {
        if (tickPosted) return
        tickPosted = true
        h.postDelayed({
            tickPosted = false
            if (!desired()) return@postDelayed
            val c = camera
            if (c != null && lastFrameAt != 0L && SystemClock.elapsedRealtime() - lastFrameAt > (if (gotFrame) STALL_MS else FIRST_FRAME_MS)) {
                Log.w(TAG, "нет кадров: способ=$way, кадры были=$gotFrame, $width×$height")
                if (!gotFrame) way = (way + 1) % WAYS
                // USB-камеру выдернули или она зависла: тихо закрываем и открываем заново через паузу
                fail("noFrames", "")
            }
            sync()
        }, TICK_MS)
    }

    private fun setState(s: String, d: String) {
        state = s
        detail = d
    }

    private fun fail(s: String, d: String) {
        closeCamera(s, d)
        retryAt = SystemClock.elapsedRealtime() + retryDelay
        retryDelay = (retryDelay * 2).coerceAtMost(RETRY_MAX_MS)
        reconnects++
    }

    private fun openCamera() {
        if (!permissionGranted()) {
            setState("noPermission", "")
            retryAt = SystemClock.elapsedRealtime() + TICK_MS
            return
        }
        val n = try {
            Camera.getNumberOfCameras()
        } catch (e: Exception) {
            0
        }
        if (n <= 0) {
            setState("noCamera", "")
            retryAt = SystemClock.elapsedRealtime() + RETRY_MAX_MS
            return
        }
        val id = if (cameraIdWanted in 0 until n) cameraIdWanted else 0
        var cam: Camera? = null
        try {
            setState("opening", "")
            cam = Camera.open(id)
            val p = cam.parameters
            Log.i(TAG, "открыта камера $id, способ=$way, форматы=${p.supportedPreviewFormats}, размеры=${p.supportedPreviewSizes?.map { "${it.width}x${it.height}" }}, сейчас=${p.previewSize?.width}x${p.previewSize?.height}/${p.previewFormat}")
            val small = way < 2
            val size = p.supportedPreviewSizes?.minByOrNull { Math.abs(it.width - (if (small) 320 else 640)) + Math.abs(it.height - (if (small) 240 else 480)) }
            if (size != null) {
                p.setPreviewSize(size.width, size.height)
                if (p.supportedPictureSizes?.any { it.width == size.width && it.height == size.height } == true) p.setPictureSize(size.width, size.height)
            }
            if (p.supportedPreviewFormats?.contains(ImageFormat.NV21) == true) p.previewFormat = ImageFormat.NV21
            val modes = p.supportedFocusModes
            if (modes != null && modes.contains(Camera.Parameters.FOCUS_MODE_CONTINUOUS_PICTURE)) {
                p.focusMode = Camera.Parameters.FOCUS_MODE_CONTINUOUS_PICTURE
            } else if (modes != null && modes.contains(Camera.Parameters.FOCUS_MODE_AUTO)) {
                p.focusMode = Camera.Parameters.FOCUS_MODE_AUTO
            }
            try {
                cam.parameters = p
            } catch (e: RuntimeException) {
                Log.w(TAG, "параметры не приняты: ${e.message}")
                // часть параметров USB-камера не принимает — работаем с теми, что есть
            }
            val ps = cam.parameters.previewSize
            width = ps.width
            height = ps.height
            previewW = width
            previewH = height
            val bytes = width * height * ImageFormat.getBitsPerPixel(ImageFormat.NV21) / 8
            cam.setPreviewCallbackWithBuffer(null)
            if (buffered()) for (i in 0 until BUFFERS) cam.addCallbackBuffer(ByteArray(bytes))
            val myGen = ++gen
            cam.setErrorCallback { _, _ -> h.post { if (myGen == gen) fail("error", "camera error") } }
            camera = cam
            openedId = id
            decoding = false
            gotFrame = false
            lastFrameAt = SystemClock.elapsedRealtime()
            winStart = lastFrameAt
            winCam = 0
            winDec = 0
            if (buffered()) {
                cam.setPreviewCallbackWithBuffer { data, c -> onFrame(data, c, myGen) }
            } else {
                cam.setPreviewCallback { data, c -> onFrame(data, c, myGen) }
            }
            bindPreview() // назначает текстуру и запускает предпросмотр; при сбое сама закрывает камеру
            if (camera == null) return
            // «ок» и сброс паузы — только когда пришёл первый кадр (onFrame)
        } catch (e: Exception) {
            try {
                cam?.release()
            } catch (_: Exception) {
            }
            camera = null
            openedId = -1
            val busy = e is RuntimeException
            Log.w(TAG, "не открылась: $e")
            setState(if (busy) "busy" else "error", e.message ?: e.javaClass.simpleName)
            retryAt = SystemClock.elapsedRealtime() + retryDelay
            retryDelay = (retryDelay * 2).coerceAtMost(RETRY_MAX_MS)
            reconnects++
        }
    }

    /// Предпросмотр идёт в текстуру Flutter (экран проверки) или в пустую текстуру (обычная работа — кадр не показывается).
    private fun bindPreview() {
        val cam = camera ?: return
        try {
            cam.stopPreview()
            val shown = preview?.surfaceTexture()
            val holder = if (shown == null && (way == 1 || way == 2)) windowHolder() else null
            if (holder != null) {
                cam.setPreviewDisplay(holder)
            } else {
                shown?.setDefaultBufferSize(width, height)
                cam.setPreviewTexture(shown ?: (sink ?: GlPreviewSink(width, height, h).also { sink = it }).texture)
            }
            cam.startPreview()
        } catch (e: Exception) {
            fail("error", e.message ?: e.javaClass.simpleName)
        }
    }

    private fun buffered(): Boolean = way == 0 || way == 3

    /// Настоящее окошко 2×2 точки в углу экрана: создаётся в главном потоке, поток камеры ждёт не дольше 1,5 с. null — окна нет.
    private fun windowHolder(): SurfaceHolder? {
        val act = context as? Activity ?: return null
        val ready = CountDownLatch(1)
        var holder: SurfaceHolder? = null
        main.post {
            val old = window
            if (old != null && old.holder.surface?.isValid == true) {
                holder = old.holder
                ready.countDown()
                return@post
            }
            if (old != null) (old.parent as? ViewGroup)?.removeView(old)
            val v = SurfaceView(act)
            window = v
            v.holder.addCallback(object : SurfaceHolder.Callback {
                override fun surfaceCreated(x: SurfaceHolder) {
                    holder = x
                    ready.countDown()
                }

                override fun surfaceChanged(x: SurfaceHolder, f: Int, w: Int, hh: Int) {}

                override fun surfaceDestroyed(x: SurfaceHolder) {}
            })
            act.addContentView(v, ViewGroup.LayoutParams(2, 2))
        }
        ready.await(1500, TimeUnit.MILLISECONDS)
        return holder
    }

    private fun closeCamera(newState: String, newDetail: String = "") {
        gen++
        val cam = camera
        camera = null
        openedId = -1
        decoding = false
        lastFrameAt = 0L
        camFps = 0.0
        decFps = 0.0
        if (cam != null) {
            try {
                cam.setPreviewCallback(null)
                cam.setErrorCallback(null)
                cam.stopPreview()
            } catch (_: Exception) {
            }
            try {
                cam.release()
            } catch (_: Exception) {
            }
        }
        try {
            sink?.release()
        } catch (_: Exception) {
        }
        sink = null
        setState(newState, newDetail)
    }

    private fun client(): BarcodeScanner = scanner ?: BarcodeScanning.getClient(
        BarcodeScannerOptions.Builder()
            .setBarcodeFormats(
                Barcode.FORMAT_EAN_13, Barcode.FORMAT_EAN_8, Barcode.FORMAT_UPC_A, Barcode.FORMAT_UPC_E,
                Barcode.FORMAT_CODE_128, Barcode.FORMAT_CODE_39, Barcode.FORMAT_QR_CODE,
            )
            .build(),
    ).also { scanner = it }

    private fun giveBack(cam: Camera?, data: ByteArray, myGen: Int) {
        if (myGen != gen || cam == null || !buffered()) return
        try {
            cam.addCallbackBuffer(data)
        } catch (_: Exception) {
            // камера уже закрыта
        }
    }

    private fun onFrame(data: ByteArray, cam: Camera, myGen: Int) {
        if (myGen != gen) return
        val now = SystemClock.elapsedRealtime()
        lastFrameAt = now
        if (!gotFrame) {
            gotFrame = true
            retryDelay = RETRY_MIN_MS
            setState("ok", "")
            Log.i(TAG, "первый кадр: способ=$way, $width×$height, байт=${data.size}")
        }
        winCam++
        if (now - winStart >= 1000) {
            val sec = (now - winStart) / 1000.0
            camFps = winCam / sec
            decFps = winDec / sec
            winStart = now
            winCam = 0
            winDec = 0
        }
        // не чаще ~7 разборов в секунду, и только один за раз: лишние кадры возвращаются камере сразу
        if (decoding || now - lastDecodeAt < MIN_DECODE_GAP_MS) {
            giveBack(cam, data, myGen)
            return
        }
        decoding = true
        lastDecodeAt = now
        winDec++
        val src: ByteArray
        val flipped = mirror
        if (flipped) {
            // зеркало: яркость по строкам переворачивается в отдельном буфере, кадр камере возвращается сразу
            val need = data.size
            val buf = flipBuf?.takeIf { it.size == need } ?: ByteArray(need).also { flipBuf = it }
            System.arraycopy(data, 0, buf, 0, need)
            for (row in 0 until height) {
                var a = row * width
                var b = a + width - 1
                while (a < b) {
                    val t = buf[a]
                    buf[a] = buf[b]
                    buf[b] = t
                    a++
                    b--
                }
            }
            giveBack(cam, data, myGen)
            src = buf
        } else {
            src = data
        }
        try {
            val image = InputImage.fromByteArray(src, width, height, 0, InputImage.IMAGE_FORMAT_NV21)
            client().process(image)
                .addOnSuccessListener(exec) { list ->
                    if (myGen == gen) {
                        for (b in list) {
                            val code = b.rawValue ?: continue
                            if (code.isEmpty() || code.length > ScannerReceiver.MAX_LENGTH) continue
                            val format = b.format
                            lastCode = code
                            lastFormat = format
                            lastCodeAt = SystemClock.elapsedRealtime()
                            main.post { onRead(code, format) }
                        }
                    }
                    decoding = false
                    if (!flipped) giveBack(cam, data, myGen)
                }
                .addOnFailureListener(exec) {
                    decoding = false
                    if (!flipped) giveBack(cam, data, myGen)
                }
        } catch (e: Exception) {
            decoding = false
            if (!flipped) giveBack(cam, data, myGen)
        }
    }

    companion object {
        private const val BUFFERS = 3
        private const val MIN_DECODE_GAP_MS = 140L // ≈ 7 разборов в секунду
        private const val TAG = "NurSunmiCam"
        private const val WAYS = 4
        private const val FIRST_FRAME_MS = 3000L
        private const val STALL_MS = 4000L
        private const val TICK_MS = 2000L
        private const val RETRY_MIN_MS = 2000L
        private const val RETRY_MAX_MS = 10000L
    }
}
