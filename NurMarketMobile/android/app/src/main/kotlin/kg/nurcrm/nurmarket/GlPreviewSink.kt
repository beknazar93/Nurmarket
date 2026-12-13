package kg.nurcrm.nurmarket

import android.graphics.SurfaceTexture
import android.opengl.EGL14
import android.opengl.EGLConfig
import android.opengl.EGLContext
import android.opengl.EGLDisplay
import android.opengl.EGLSurface
import android.opengl.GLES11Ext
import android.opengl.GLES20
import android.os.Handler

// 2026-12-13 (T2 Mini, журнал терминала): USB-камера окна SCAN открывалась, но не присылала ни одного кадра — предпросмотр шёл
// в текстуру, из которой картинку никто не забирал. Здесь настоящий приёмник без показа на экране: невидимый GL-контекст 1×1,
// каждый кадр забирается через updateTexImage, и очередь буферов драйвера не останавливается. Весь класс — только в потоке камеры.
class GlPreviewSink(width: Int, height: Int, handler: Handler) {
    private var display: EGLDisplay = EGL14.EGL_NO_DISPLAY
    private var context: EGLContext = EGL14.EGL_NO_CONTEXT
    private var surface: EGLSurface = EGL14.EGL_NO_SURFACE
    private val tex = IntArray(1)
    private var released = false
    val texture: SurfaceTexture

    init {
        display = EGL14.eglGetDisplay(EGL14.EGL_DEFAULT_DISPLAY)
        val ver = IntArray(2)
        check(EGL14.eglInitialize(display, ver, 0, ver, 1)) { "eglInitialize" }
        val cfgs = arrayOfNulls<EGLConfig>(1)
        val num = IntArray(1)
        val attrs = intArrayOf(
            EGL14.EGL_RENDERABLE_TYPE, EGL14.EGL_OPENGL_ES2_BIT, EGL14.EGL_SURFACE_TYPE, EGL14.EGL_PBUFFER_BIT,
            EGL14.EGL_RED_SIZE, 8, EGL14.EGL_GREEN_SIZE, 8, EGL14.EGL_BLUE_SIZE, 8, EGL14.EGL_NONE,
        )
        check(EGL14.eglChooseConfig(display, attrs, 0, cfgs, 0, 1, num, 0) && num[0] > 0) { "eglChooseConfig" }
        context = EGL14.eglCreateContext(display, cfgs[0], EGL14.EGL_NO_CONTEXT, intArrayOf(EGL14.EGL_CONTEXT_CLIENT_VERSION, 2, EGL14.EGL_NONE), 0)
        surface = EGL14.eglCreatePbufferSurface(display, cfgs[0], intArrayOf(EGL14.EGL_WIDTH, 1, EGL14.EGL_HEIGHT, 1, EGL14.EGL_NONE), 0)
        check(EGL14.eglMakeCurrent(display, surface, surface, context)) { "eglMakeCurrent" }
        GLES20.glGenTextures(1, tex, 0)
        GLES20.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, tex[0])
        texture = SurfaceTexture(tex[0])
        texture.setDefaultBufferSize(width, height)
        texture.setOnFrameAvailableListener({
            if (!released) {
                try {
                    EGL14.eglMakeCurrent(display, surface, surface, context)
                    it.updateTexImage()
                } catch (_: Exception) {
                    // камера закрывается — кадр не нужен
                }
            }
        }, handler)
    }

    fun release() {
        if (released) return
        released = true
        try {
            texture.setOnFrameAvailableListener(null)
            texture.release()
            GLES20.glDeleteTextures(1, tex, 0)
            EGL14.eglMakeCurrent(display, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_CONTEXT)
            EGL14.eglDestroySurface(display, surface)
            EGL14.eglDestroyContext(display, context)
            EGL14.eglReleaseThread() // дисплей общий с Flutter — eglTerminate нельзя
        } catch (_: Exception) {
        }
    }
}
