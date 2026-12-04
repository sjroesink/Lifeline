package ink.roes.lifeline

import android.app.Activity
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.runtime.SideEffect
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.view.WindowCompat

// Palette harmonized with the Lifeline web workspace (warm paper + deep forest green).
internal object LifelineColors {
    val ForestInk = Color(0xFF19392F)
    val ForestMid = Color(0xFF2E5445)
    val LeafContainer = Color(0xFFD8E6C6)
    val LeafText = Color(0xFF173527)
    val PaperBg = Color(0xFFF7F6F0)
    val PaperSurface = Color(0xFFFFFEFA)
    val LinenNav = Color(0xFFEEEFE5)
    val LinenCard = Color(0xFFF2F3EA)
    val MutedSage = Color(0xFF5D6D62)
    val WarmLine = Color(0xFFD9DDD0)
    val WarmLineSubtle = Color(0xFFE6E8DC)

    val StatusGreen = Color(0xFF3E7C4E)
    val StatusGreenContainer = Color(0xFFDFF0E2)
    val StatusAmber = Color(0xFFB56E27)
    val StatusAmberContainer = Color(0xFFFAECD8)
    val StatusRed = Color(0xFFB33A3A)
    val StatusRedContainer = Color(0xFFFCE4E4)

    // Dark theme counterparts for OLED screens (e.g. Pixel 9 Pro).
    val DarkBg = Color(0xFF101714)
    val DarkSurface = Color(0xFF17201C)
    val DarkSurfaceHigh = Color(0xFF202C26)
    val DarkNav = Color(0xFF141C18)
    val DarkPrimary = Color(0xFFA7D3AA)
    val DarkOnPrimary = Color(0xFF102E1D)
    val DarkPrimaryContainer = Color(0xFF244333)
    val DarkOnPrimaryContainer = Color(0xFFD8EED8)
    val DarkText = Color(0xFFEAECE6)
    val DarkMuted = Color(0xFF9EACA2)
    val DarkLine = Color(0xFF2D3B33)

    val DarkStatusGreen = Color(0xFF81C78C)
    val DarkStatusGreenContainer = Color(0xFF1E3926)
    val DarkStatusAmber = Color(0xFFE5A75E)
    val DarkStatusAmberContainer = Color(0xFF3C2B16)
    val DarkStatusRed = Color(0xFFF08B8B)
    val DarkStatusRedContainer = Color(0xFF421E1E)
}

private val LightColorScheme = lightColorScheme(
    primary = LifelineColors.ForestInk,
    onPrimary = Color.White,
    primaryContainer = LifelineColors.LeafContainer,
    onPrimaryContainer = LifelineColors.LeafText,
    secondary = LifelineColors.ForestMid,
    onSecondary = Color.White,
    secondaryContainer = Color(0xFFE4EBDC),
    onSecondaryContainer = LifelineColors.ForestInk,
    tertiary = LifelineColors.StatusAmber,
    onTertiary = Color.White,
    tertiaryContainer = LifelineColors.StatusAmberContainer,
    onTertiaryContainer = Color(0xFF5A330B),
    background = LifelineColors.PaperBg,
    onBackground = LifelineColors.ForestInk,
    surface = LifelineColors.PaperSurface,
    onSurface = LifelineColors.ForestInk,
    surfaceVariant = LifelineColors.LinenCard,
    onSurfaceVariant = LifelineColors.MutedSage,
    surfaceContainerLowest = LifelineColors.PaperSurface,
    surfaceContainerLow = Color(0xFFF9F9F3),
    surfaceContainer = LifelineColors.LinenNav,
    surfaceContainerHigh = Color(0xFFE8EAE0),
    surfaceContainerHighest = Color(0xFFE1E4D8),
    outline = LifelineColors.WarmLine,
    outlineVariant = LifelineColors.WarmLineSubtle,
    error = LifelineColors.StatusRed,
    onError = Color.White,
    errorContainer = LifelineColors.StatusRedContainer,
    onErrorContainer = Color(0xFF5C1515),
)

private val DarkColorScheme = darkColorScheme(
    primary = LifelineColors.DarkPrimary,
    onPrimary = LifelineColors.DarkOnPrimary,
    primaryContainer = LifelineColors.DarkPrimaryContainer,
    onPrimaryContainer = LifelineColors.DarkOnPrimaryContainer,
    secondary = Color(0xFF9AC0A4),
    onSecondary = Color(0xFF153020),
    secondaryContainer = Color(0xFF24372C),
    onSecondaryContainer = Color(0xFFD3E6D6),
    tertiary = LifelineColors.DarkStatusAmber,
    onTertiary = Color(0xFF3A2105),
    tertiaryContainer = LifelineColors.DarkStatusAmberContainer,
    onTertiaryContainer = Color(0xFFFCD9B0),
    background = LifelineColors.DarkBg,
    onBackground = LifelineColors.DarkText,
    surface = LifelineColors.DarkSurface,
    onSurface = LifelineColors.DarkText,
    surfaceVariant = LifelineColors.DarkSurfaceHigh,
    onSurfaceVariant = LifelineColors.DarkMuted,
    surfaceContainerLowest = Color(0xFF0D1310),
    surfaceContainerLow = LifelineColors.DarkSurface,
    surfaceContainer = LifelineColors.DarkNav,
    surfaceContainerHigh = LifelineColors.DarkSurfaceHigh,
    surfaceContainerHighest = Color(0xFF293730),
    outline = LifelineColors.DarkLine,
    outlineVariant = Color(0xFF233029),
    error = LifelineColors.DarkStatusRed,
    onError = Color(0xFF4F1313),
    errorContainer = LifelineColors.DarkStatusRedContainer,
    onErrorContainer = Color(0xFFFFDADA),
)

private val LifelineTypography = Typography(
    headlineLarge = TextStyle(fontSize = 30.sp, lineHeight = 36.sp, fontWeight = FontWeight.SemiBold, letterSpacing = (-0.5).sp),
    headlineMedium = TextStyle(fontSize = 24.sp, lineHeight = 30.sp, fontWeight = FontWeight.SemiBold, letterSpacing = (-0.3).sp),
    headlineSmall = TextStyle(fontSize = 20.sp, lineHeight = 26.sp, fontWeight = FontWeight.SemiBold, letterSpacing = (-0.2).sp),
    titleLarge = TextStyle(fontSize = 18.sp, lineHeight = 24.sp, fontWeight = FontWeight.SemiBold),
    titleMedium = TextStyle(fontSize = 15.sp, lineHeight = 21.sp, fontWeight = FontWeight.SemiBold),
    titleSmall = TextStyle(fontSize = 13.sp, lineHeight = 18.sp, fontWeight = FontWeight.SemiBold),
    bodyLarge = TextStyle(fontSize = 15.sp, lineHeight = 22.sp, fontWeight = FontWeight.Normal),
    bodyMedium = TextStyle(fontSize = 14.sp, lineHeight = 20.sp, fontWeight = FontWeight.Normal),
    bodySmall = TextStyle(fontSize = 12.sp, lineHeight = 17.sp, fontWeight = FontWeight.Normal),
    labelLarge = TextStyle(fontSize = 14.sp, lineHeight = 18.sp, fontWeight = FontWeight.SemiBold),
    labelMedium = TextStyle(fontSize = 12.sp, lineHeight = 16.sp, fontWeight = FontWeight.Medium),
    labelSmall = TextStyle(fontSize = 11.sp, lineHeight = 14.sp, fontWeight = FontWeight.Medium, letterSpacing = 0.2.sp),
)

private val LifelineShapes = Shapes(
    extraSmall = RoundedCornerShape(8.dp),
    small = RoundedCornerShape(12.dp),
    medium = RoundedCornerShape(16.dp),
    large = RoundedCornerShape(22.dp),
    extraLarge = RoundedCornerShape(28.dp),
)

internal enum class StatusTone { Neutral, Positive, Warning, Danger }

@Composable
internal fun statusColors(tone: StatusTone): Pair<Color, Color> {
    val dark = isSystemInDarkTheme()
    return when (tone) {
        StatusTone.Positive -> if (dark) LifelineColors.DarkStatusGreenContainer to LifelineColors.DarkStatusGreen
            else LifelineColors.StatusGreenContainer to LifelineColors.StatusGreen
        StatusTone.Warning -> if (dark) LifelineColors.DarkStatusAmberContainer to LifelineColors.DarkStatusAmber
            else LifelineColors.StatusAmberContainer to LifelineColors.StatusAmber
        StatusTone.Danger -> if (dark) LifelineColors.DarkStatusRedContainer to LifelineColors.DarkStatusRed
            else LifelineColors.StatusRedContainer to LifelineColors.StatusRed
        StatusTone.Neutral -> MaterialTheme.colorScheme.surfaceVariant to MaterialTheme.colorScheme.onSurfaceVariant
    }
}

@Composable
internal fun LifelineTheme(content: @Composable () -> Unit) {
    val dark = isSystemInDarkTheme()
    val view = LocalView.current
    if (!view.isInEditMode) {
        SideEffect {
            val window = (view.context as? Activity)?.window ?: return@SideEffect
            val controller = WindowCompat.getInsetsController(window, view)
            controller.isAppearanceLightStatusBars = !dark
            controller.isAppearanceLightNavigationBars = !dark
        }
    }
    MaterialTheme(
        colorScheme = if (dark) DarkColorScheme else LightColorScheme,
        typography = LifelineTypography,
        shapes = LifelineShapes,
        content = content
    )
}

@Composable
internal fun LifelineCard(
    modifier: Modifier = Modifier,
    containerColor: Color = MaterialTheme.colorScheme.surface,
    borderColor: Color = MaterialTheme.colorScheme.outlineVariant,
    shape: Shape = MaterialTheme.shapes.large,
    onClick: (() -> Unit)? = null,
    content: @Composable ColumnScope.() -> Unit,
) {
    val colors = CardDefaults.outlinedCardColors(containerColor = containerColor)
    val border = BorderStroke(1.dp, borderColor)
    if (onClick != null) {
        OutlinedCard(onClick = onClick, modifier = modifier, shape = shape, colors = colors, border = border, content = content)
    } else {
        OutlinedCard(modifier = modifier, shape = shape, colors = colors, border = border, content = content)
    }
}

@Composable
internal fun StatusBadge(
    text: String,
    tone: StatusTone,
    modifier: Modifier = Modifier,
    iconRes: Int? = null,
) {
    val (bg, fg) = statusColors(tone)
    Surface(modifier = modifier, color = bg, shape = CircleShape) {
        Row(
            modifier = Modifier.padding(horizontal = 10.dp, vertical = 4.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(5.dp),
        ) {
            if (iconRes != null) {
                Icon(painterResource(iconRes), contentDescription = null, tint = fg, modifier = Modifier.size(13.dp))
            }
            Text(text, style = MaterialTheme.typography.labelMedium, color = fg, maxLines = 1)
        }
    }
}

@Composable
internal fun TintedIconBadge(
    iconRes: Int,
    modifier: Modifier = Modifier,
    size: Dp = 40.dp,
    iconSize: Dp = 20.dp,
    containerColor: Color = MaterialTheme.colorScheme.primaryContainer,
    tint: Color = MaterialTheme.colorScheme.onPrimaryContainer,
) {
    Surface(modifier = modifier.size(size), shape = CircleShape, color = containerColor) {
        Box(contentAlignment = Alignment.Center) {
            Icon(painterResource(iconRes), contentDescription = null, tint = tint, modifier = Modifier.size(iconSize))
        }
    }
}

@Composable
internal fun SectionHeader(
    title: String,
    modifier: Modifier = Modifier,
    subtitle: String? = null,
    actionLabel: String? = null,
    onAction: (() -> Unit)? = null,
) {
    Row(
        modifier = modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween,
    ) {
        Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(title, style = MaterialTheme.typography.titleMedium, color = MaterialTheme.colorScheme.onBackground)
            if (subtitle != null) {
                Text(subtitle, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
        if (actionLabel != null && onAction != null) {
            TextButton(onClick = onAction, contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp)) {
                Text(actionLabel)
            }
        }
    }
}

internal fun iconForEntryType(typeKey: String): Int = when (typeKey.lowercase()) {
    "coffee", "koffie", "caffeine" -> R.drawable.ic_coffee
    "water", "drink", "hydration" -> R.drawable.ic_water
    "energy", "energie" -> R.drawable.ic_energy
    "mood", "stemming" -> R.drawable.ic_mood
    "headache", "hoofdpijn", "symptom", "pain" -> R.drawable.ic_headache
    else -> R.drawable.ic_star
}

internal fun iconForTravelMode(mode: TravelMode): Int = when (mode) {
    TravelMode.WALK -> R.drawable.ic_walk
    TravelMode.CYCLE -> R.drawable.ic_bike
    TravelMode.CAR, TravelMode.VEHICLE -> R.drawable.ic_car
    TravelMode.TRAIN -> R.drawable.ic_train
    TravelMode.OTHER -> R.drawable.ic_route
    TravelMode.NONE, TravelMode.UNKNOWN -> R.drawable.ic_place
}
