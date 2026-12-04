package ink.roes.lifeline

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Bundle
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.camera.core.Camera
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.BlendMode
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

class QrScanActivity : ComponentActivity() {
    companion object {
        const val EXTRA_ORIGIN = "origin"
        const val EXTRA_CODE = "code"
    }

    private val analyzerExecutor = Executors.newSingleThreadExecutor()
    private val delivered = AtomicBoolean(false)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        setContent {
            LifelineTheme {
                ScannerScreen(
                    onScanned = { payload ->
                        if (delivered.compareAndSet(false, true)) {
                            setResult(
                                RESULT_OK,
                                Intent()
                                    .putExtra(EXTRA_ORIGIN, payload.origin)
                                    .putExtra(EXTRA_CODE, payload.code),
                            )
                            finish()
                        }
                    },
                    onClose = { finish() },
                )
            }
        }
    }

    override fun onDestroy() {
        analyzerExecutor.shutdown()
        super.onDestroy()
    }

    @Composable
    private fun ScannerScreen(
        onScanned: (PairingQrPayload) -> Unit,
        onClose: () -> Unit,
    ) {
        val context = LocalContext.current
        val lifecycleOwner = LocalLifecycleOwner.current
        var granted by remember {
            mutableStateOf(
                ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED
            )
        }
        var deniedOnce by remember { mutableStateOf(false) }
        var cameraError by remember { mutableStateOf(false) }
        var wrongQr by remember { mutableStateOf(false) }
        var torchOn by remember { mutableStateOf(false) }
        var hasFlash by remember { mutableStateOf(false) }
        var camera by remember { mutableStateOf<Camera?>(null) }

        val permissionLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { ok ->
            granted = ok
            if (!ok) deniedOnce = true
        }

        DisposableEffect(lifecycleOwner) {
            val observer = LifecycleEventObserver { _, event ->
                if (event == Lifecycle.Event.ON_RESUME) {
                    granted = ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) ==
                        PackageManager.PERMISSION_GRANTED
                }
            }
            lifecycleOwner.lifecycle.addObserver(observer)
            onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
        }

        LaunchedEffect(Unit) {
            if (!granted) permissionLauncher.launch(Manifest.permission.CAMERA)
        }

        Box(modifier = Modifier.fillMaxSize().background(Color(0xFF0E1512))) {
            if (granted && !cameraError) {
                AndroidView(
                    modifier = Modifier.fillMaxSize(),
                    factory = { ctx ->
                        val previewView = PreviewView(ctx).apply {
                            implementationMode = PreviewView.ImplementationMode.COMPATIBLE
                            scaleType = PreviewView.ScaleType.FILL_CENTER
                        }
                        val future = ProcessCameraProvider.getInstance(ctx)
                        future.addListener({
                            try {
                                val provider = future.get()
                                val preview = Preview.Builder().build().also {
                                    it.surfaceProvider = previewView.surfaceProvider
                                }
                                val analysis = ImageAnalysis.Builder()
                                    .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                                    .build()
                                analysis.setAnalyzer(analyzerExecutor) { image ->
                                    processFrame(
                                        image = image,
                                        onValid = { payload -> runOnUiThread { onScanned(payload) } },
                                        onOtherQr = { runOnUiThread { wrongQr = true } },
                                    )
                                }
                                provider.unbindAll()
                                val bound = provider.bindToLifecycle(
                                    lifecycleOwner,
                                    CameraSelector.DEFAULT_BACK_CAMERA,
                                    preview,
                                    analysis,
                                )
                                camera = bound
                                hasFlash = bound.cameraInfo.hasFlashUnit()
                            } catch (_: Exception) {
                                cameraError = true
                            }
                        }, ContextCompat.getMainExecutor(ctx))
                        previewView
                    },
                )

                // Dark scrim with transparent rounded scanning cutout and corner brackets
                Canvas(
                    modifier = Modifier
                        .fillMaxSize()
                        .graphicsLayer { compositingStrategy = CompositingStrategy.Offscreen },
                ) {
                    drawRect(Color.Black.copy(alpha = 0.56f))
                    val boxSize = (minOf(size.width, size.height) * 0.68f).coerceIn(220.dp.toPx(), 320.dp.toPx())
                    val left = (size.width - boxSize) / 2f
                    val top = (size.height - boxSize) / 2f
                    val radius = 24.dp.toPx()

                    drawRoundRect(
                        color = Color.Transparent,
                        topLeft = Offset(left, top),
                        size = Size(boxSize, boxSize),
                        cornerRadius = CornerRadius(radius, radius),
                        blendMode = BlendMode.Clear,
                    )
                    drawRoundRect(
                        color = Color(0xFFD8E6C6),
                        topLeft = Offset(left, top),
                        size = Size(boxSize, boxSize),
                        cornerRadius = CornerRadius(radius, radius),
                        style = Stroke(width = 3.dp.toPx(), cap = StrokeCap.Round),
                    )
                }
            } else {
                // Permission denied or camera unavailable fallback
                Column(
                    modifier = Modifier
                        .align(Alignment.Center)
                        .padding(28.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.spacedBy(14.dp),
                ) {
                    TintedIconBadge(R.drawable.ic_qr_code, size = 56.dp, iconSize = 28.dp)
                    Text(
                        stringResource(
                            if (cameraError) R.string.pair_qr_camera_unavailable
                            else R.string.pair_qr_camera_needed
                        ),
                        style = MaterialTheme.typography.titleMedium,
                        color = Color.White,
                        textAlign = TextAlign.Center,
                    )
                    if (!cameraError && deniedOnce) {
                        Button(onClick = {
                            runCatching {
                                startActivity(
                                    Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:$packageName"))
                                )
                            }
                        }) {
                            Text(stringResource(R.string.pair_qr_open_settings))
                        }
                    } else if (!cameraError) {
                        Button(onClick = { permissionLauncher.launch(Manifest.permission.CAMERA) }) {
                            Text(stringResource(R.string.pair_qr_grant_camera))
                        }
                    }
                    OutlinedButton(onClick = onClose) {
                        Text(stringResource(R.string.cancel), color = Color.White)
                    }
                }
            }

            // Top bar overlay
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .safeDrawingPadding()
                    .padding(horizontal = 16.dp, vertical = 12.dp),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Surface(
                    onClick = onClose,
                    color = Color.Black.copy(alpha = 0.5f),
                    shape = CircleShape,
                ) {
                    Icon(
                        painterResource(R.drawable.ic_arrow_back),
                        contentDescription = stringResource(R.string.close),
                        tint = Color.White,
                        modifier = Modifier.padding(10.dp).size(22.dp),
                    )
                }
                Text(
                    stringResource(R.string.pair_qr_title),
                    style = MaterialTheme.typography.titleMedium,
                    color = Color.White,
                )
                if (hasFlash && granted && !cameraError) {
                    Surface(
                        onClick = {
                            val next = !torchOn
                            torchOn = next
                            camera?.cameraControl?.enableTorch(next)
                        },
                        color = if (torchOn) Color(0xFFD8E6C6) else Color.Black.copy(alpha = 0.5f),
                        shape = CircleShape,
                    ) {
                        Icon(
                            painterResource(if (torchOn) R.drawable.ic_flash_on else R.drawable.ic_flash_off),
                            contentDescription = stringResource(R.string.pair_qr_torch),
                            tint = if (torchOn) Color(0xFF173527) else Color.White,
                            modifier = Modifier.padding(10.dp).size(22.dp),
                        )
                    }
                } else {
                    Spacer(Modifier.size(42.dp))
                }
            }

            // Bottom hint pill
            if (granted && !cameraError) {
                Column(
                    modifier = Modifier
                        .align(Alignment.BottomCenter)
                        .safeDrawingPadding()
                        .padding(horizontal = 24.dp, vertical = 28.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    if (wrongQr) {
                        Surface(color = Color(0xFFB56E27), shape = CircleShape) {
                            Text(
                                stringResource(R.string.pair_qr_invalid),
                                style = MaterialTheme.typography.labelMedium,
                                color = Color.White,
                                modifier = Modifier.padding(horizontal = 14.dp, vertical = 7.dp),
                            )
                        }
                    }
                    Surface(color = Color.Black.copy(alpha = 0.62f), shape = MaterialTheme.shapes.large) {
                        Text(
                            stringResource(R.string.pair_qr_hint),
                            style = MaterialTheme.typography.bodyMedium,
                            color = Color.White,
                            textAlign = TextAlign.Center,
                            modifier = Modifier.padding(horizontal = 18.dp, vertical = 12.dp),
                        )
                    }
                }
            }
        }
    }

    private fun processFrame(
        image: ImageProxy,
        onValid: (PairingQrPayload) -> Unit,
        onOtherQr: () -> Unit,
    ) {
        try {
            if (delivered.get()) return
            val plane = image.planes.firstOrNull() ?: return
            val buffer = plane.buffer
            val data = ByteArray(buffer.remaining())
            buffer.get(data)
            val text = PairingQr.decodeYuv(data, image.width, image.height, plane.rowStride) ?: return
            val parsed = PairingQr.parse(text)
            if (parsed != null) onValid(parsed) else onOtherQr()
        } finally {
            image.close()
        }
    }
}
