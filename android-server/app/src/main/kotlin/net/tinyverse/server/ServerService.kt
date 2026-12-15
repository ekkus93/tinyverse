package net.tinyverse.server

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.ConnectivityManager
import android.net.wifi.WifiManager
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.PowerManager
import java.io.File
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit

/** What the screen shows. Written by the service, read by the activity on the main thread. */
data class ServerState(
    val phase: Phase = Phase.STOPPED,
    val world: String? = null,
    val usersOnline: Int = 0,
    val addresses: List<ShareAddress> = emptyList(),
    val error: String? = null,
) {
    enum class Phase { STOPPED, STARTING, RUNNING, STOPPING }
}

/**
 * Runs one world in a `specialUse` foreground service. Every native call happens on one worker thread. A
 * partial wake lock and a Wi-Fi lock are held while it runs; the ongoing notification shows the world, the
 * people online and a Stop action.
 */
class ServerService : Service() {
    private val worker: ScheduledExecutorService = Executors.newSingleThreadScheduledExecutor()
    private var poll: ScheduledFuture<*>? = null
    private var wakeLock: PowerManager.WakeLock? = null
    private var wifiLock: WifiManager.WifiLock? = null
    private var worldName: String = ""
    private var started = false

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        // A foreground service must call startForeground soon after startForegroundService, whatever the action.
        showForeground(notification("Starting…"))
        if (intent?.action == ACTION_STOP) {
            worker.execute { stopWorld() }
        } else {
            val world = intent?.getStringExtra(EXTRA_WORLD)
            val port = intent?.getIntExtra(EXTRA_PORT, PortSetting.DEFAULT) ?: PortSetting.DEFAULT
            worker.execute { startWorld(world, port) }
        }
        // Not restarted if Android ends the process (spec section 5).
        return START_NOT_STICKY
    }

    private fun startWorld(world: String?, port: Int) {
        if (started) return
        if (world == null) {
            publish(ServerState(ServerState.Phase.STOPPED, error = "No world was chosen"))
            endService()
            return
        }
        worldName = world
        publish(ServerState(ServerState.Phase.STARTING, world))
        try {
            acquireLocks()
            NativeServer.init(File(filesDir, "worlds").path)
            NativeServer.start(world, port)
            started = true
            applyListeners()
            refresh()
            poll = worker.scheduleWithFixedDelay({ refresh() }, 3, 3, TimeUnit.SECONDS)
        } catch (e: Throwable) {
            releaseLocks()
            publish(ServerState(ServerState.Phase.STOPPED, world, error = e.message ?: e.toString()))
            endService()
        }
    }

    /** AS3: the current Wi-Fi address if there is one. AS4 replaces this with the full rule. */
    private fun applyListeners() {
        try {
            val cm = getSystemService(ConnectivityManager::class.java)
            val ip = WifiAddress.current(cm)
            NativeServer.setListeners(if (ip == null) "[]" else "[\"$ip\"]")
        } catch (e: Throwable) {
            // The loopback listener keeps working; the screen shows no network address.
        }
    }

    private fun refresh() {
        try {
            val s = ServerStatus.parse(NativeServer.status())
            if (!s.running) return
            publish(ServerState(ServerState.Phase.RUNNING, s.world, s.usersOnline, s.addresses))
            getSystemService(NotificationManager::class.java)
                .notify(NOTIFICATION_ID, notification(summary(s.world ?: worldName, s.usersOnline)))
        } catch (_: Throwable) {
        }
    }

    private fun stopWorld() {
        poll?.cancel(false)
        publish(state.copy(phase = ServerState.Phase.STOPPING))
        var error: String? = null
        try {
            if (started) NativeServer.stop() // saves the world
        } catch (e: Throwable) {
            error = e.message ?: e.toString()
        }
        started = false
        releaseLocks()
        publish(ServerState(ServerState.Phase.STOPPED, worldName, error = error))
        endService()
    }

    private fun endService() {
        Handler(Looper.getMainLooper()).post {
            stopForeground(STOP_FOREGROUND_REMOVE)
            stopSelf()
        }
    }

    override fun onDestroy() {
        // Android is ending the service without a Stop (for example the task was removed): save and release.
        poll?.cancel(false)
        worker.execute {
            if (started) {
                try { NativeServer.stop() } catch (_: Throwable) {}
                started = false
            }
            releaseLocks()
            if (state.phase != ServerState.Phase.STOPPED) publish(ServerState())
        }
        worker.shutdown()
        super.onDestroy()
    }

    private fun acquireLocks() {
        if (wakeLock == null) {
            val pm = getSystemService(PowerManager::class.java)
            wakeLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "tinyverse:server").apply {
                setReferenceCounted(false)
                acquire()
            }
        }
        if (wifiLock == null) {
            val wm = applicationContext.getSystemService(Context.WIFI_SERVICE) as WifiManager
            @Suppress("DEPRECATION")
            wifiLock = wm.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "tinyverse:server").apply {
                setReferenceCounted(false)
                acquire()
            }
        }
    }

    private fun releaseLocks() {
        wakeLock?.takeIf { it.isHeld }?.release()
        wakeLock = null
        wifiLock?.takeIf { it.isHeld }?.release()
        wifiLock = null
    }

    private fun showForeground(n: Notification) {
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(
            NotificationChannel(CHANNEL, "Running world", NotificationManager.IMPORTANCE_LOW),
        )
        startForeground(NOTIFICATION_ID, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
    }

    private fun notification(text: String): Notification {
        val open = PendingIntent.getActivity(
            this, 0, Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val stop = PendingIntent.getService(
            this, 1, Intent(this, ServerService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        return Notification.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle("Tinyverse Server")
            .setContentText(text)
            .setContentIntent(open)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE)
            .addAction(Notification.Action.Builder(null, "Stop", stop).build())
            .build()
    }

    companion object {
        const val ACTION_START = "net.tinyverse.server.START"
        const val ACTION_STOP = "net.tinyverse.server.STOP"
        const val EXTRA_WORLD = "world"
        const val EXTRA_PORT = "port"
        private const val CHANNEL = "world"
        private const val NOTIFICATION_ID = 1

        fun summary(world: String, people: Int): String =
            "$world is running · $people ${if (people == 1) "person" else "people"}"

        @Volatile var state = ServerState()
            private set
        private val main = Handler(Looper.getMainLooper())
        @Volatile var listener: ((ServerState) -> Unit)? = null

        private fun publish(s: ServerState) {
            state = s
            main.post { listener?.invoke(s) }
        }

        fun start(context: Context, world: String, port: Int) {
            context.startForegroundService(
                Intent(context, ServerService::class.java).setAction(ACTION_START)
                    .putExtra(EXTRA_WORLD, world).putExtra(EXTRA_PORT, port),
            )
        }

        fun stop(context: Context) {
            context.startService(Intent(context, ServerService::class.java).setAction(ACTION_STOP))
        }
    }
}
