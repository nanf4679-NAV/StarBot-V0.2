package app.agy.workbench;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.graphics.Typeface;
import android.view.View;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

/**
 * 100% 纯原生 android.graphics.Canvas 矢量角色头像与群组拼图头像控件。
 * 采用深邃神秘星空（Starry Cosmos）协调配色，全文件零绿色。
 */
final class AvatarView extends View {
    private static final Map<String, String> FACE_TO_KEY = new HashMap<>();
    private static final int[][] CUSTOM_TONES = new int[][]{
            {0xFF1E1B4B, 0xFF4C3FD9, 0xFFC4B5FD},
            {0xFF142448, 0xFF2B59A8, 0xFF7DD3FC},
            {0xFF261838, 0xFF6B3FA0, 0xFFF0ABFC},
            {0xFF261F14, 0xFF8A6826, 0xFFFCD34D},
            {0xFF192242, 0xFF3E5296, 0xFFA5B4FC}
    };

    static {
        FACE_TO_KEY.put("\uD83E\uDD8A", "lead");       // 🦊
        FACE_TO_KEY.put("\uD83D\uDC2C", "pal");        // 🐬
        FACE_TO_KEY.put("\uD83E\uDD89", "research");   // 🦉
        FACE_TO_KEY.put("\uD83D\uDC3B", "builder");    // 🐻
        FACE_TO_KEY.put("\uD83D\uDC3C", "verifier");   // 🐼
        FACE_TO_KEY.put("\uD83D\uDC27", "planner");    // 🐧
        FACE_TO_KEY.put("\uD83D\uDC31", "writer");     // 🐱
        FACE_TO_KEY.put("\uD83D\uDC30", "companion");  // 🐰
        FACE_TO_KEY.put("\uD83D\uDC36", "companion2"); // 🐶
    }

    private final Paint fillPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint strokePaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint textPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Path path = new Path();
    private final Path clipPath = new Path();
    private final RectF rect = new RectF();

    private String singleArtKey;
    private String fallbackGlyph = "✦";
    private String hashSeed = "role";
    private boolean isGroupMode = false;
    private List<Models.RoleItem> groupMembers = Collections.emptyList();
    private int groupTotalCount = 0;

    AvatarView(Context context) {
        super(context);
        fillPaint.setStyle(Paint.Style.FILL);
        strokePaint.setStyle(Paint.Style.STROKE);
        strokePaint.setStrokeCap(Paint.Cap.ROUND);
        strokePaint.setStrokeJoin(Paint.Join.ROUND);
        textPaint.setTextAlign(Paint.Align.CENTER);
        textPaint.setTypeface(Typeface.DEFAULT_BOLD);
    }

    AvatarView setRole(Models.RoleItem role) {
        this.isGroupMode = false;
        this.groupMembers = Collections.emptyList();
        if (role == null) {
            this.singleArtKey = "lead";
            this.fallbackGlyph = "星";
            this.hashSeed = "default";
        } else {
            this.singleArtKey = resolveArtKey(role.id, role.avatar);
            this.fallbackGlyph = (role.avatar != null && !role.avatar.isEmpty())
                    ? role.avatar
                    : (!role.name.isEmpty() ? role.name.substring(0, 1) : "✦");
            this.hashSeed = role.id;
        }
        invalidate();
        return this;
    }

    AvatarView setArtKey(String key) {
        this.isGroupMode = false;
        this.singleArtKey = key;
        this.hashSeed = key != null ? key : "pal";
        invalidate();
        return this;
    }

    AvatarView setGroup(List<Models.RoleItem> members, int totalCount) {
        this.isGroupMode = true;
        this.groupMembers = members != null ? new ArrayList<>(members) : Collections.<Models.RoleItem>emptyList();
        this.groupTotalCount = Math.max(totalCount, this.groupMembers.size());
        invalidate();
        return this;
    }

    static String resolveArtKey(String roleId, String avatarEmoji) {
        if ("pal".equals(roleId)) return "pal";
        if (avatarEmoji != null && FACE_TO_KEY.containsKey(avatarEmoji)) {
            return FACE_TO_KEY.get(avatarEmoji);
        }
        if (avatarEmoji == null || avatarEmoji.isEmpty()) {
            if ("lead".equals(roleId) || "research".equals(roleId) || "builder".equals(roleId)
                    || "verifier".equals(roleId) || "planner".equals(roleId) || "writer".equals(roleId)
                    || "companion".equals(roleId) || "companion2".equals(roleId)) {
                return roleId;
            }
        }
        return null;
    }

    static int ringColorForKey(String key) {
        if (key == null) return 0xFF364580;
        switch (key) {
            case "lead": return 0xFF6B52B8;
            case "pal": return 0xFF2E6BB5;
            case "research": return 0xFF6E563A;
            case "builder": return 0xFF5D4BA8;
            case "verifier": return 0xFF355E9E;
            case "planner": return 0xFF47589E;
            case "writer": return 0xFF704E85;
            case "companion": return 0xFF6D4478;
            case "companion2": return 0xFF755B3C;
            default: return 0xFF364580;
        }
    }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        float w = getWidth();
        float h = getHeight();
        float size = Math.min(w, h);
        if (size <= 2f) return;

        float ox = (w - size) * 0.5f;
        float oy = (h - size) * 0.5f;

        canvas.save();
        canvas.translate(ox, oy);
        float scale = size / 64f;
        canvas.scale(scale, scale);

        if (isGroupMode) {
            drawGroupCollage(canvas);
        } else {
            drawRolePortrait(canvas, singleArtKey, hashSeed, fallbackGlyph, true);
        }
        canvas.restore();
    }

    private void drawGroupCollage(Canvas canvas) {
        clipPath.reset();
        rect.set(0.75f, 0.75f, 63.25f, 63.25f);
        clipPath.addRoundRect(rect, 18f, 18f, Path.Direction.CW);

        fill(canvas, 0xFF131B38, 255);
        canvas.drawPath(clipPath, fillPaint);

        int count = groupMembers.size();
        int visible = groupTotalCount > 4 ? Math.min(3, count) : Math.min(4, count);
        if (visible == 0) {
            drawCustomFallback(canvas, "group", "群", true);
            return;
        }
        if (visible == 1) {
            Models.RoleItem m = groupMembers.get(0);
            drawCellPortrait(canvas, m, 4f, 4f, 56f);
        } else if (visible == 2 && groupTotalCount == 2) {
            drawCellPortrait(canvas, groupMembers.get(0), 4f, 17f, 26.5f);
            drawCellPortrait(canvas, groupMembers.get(1), 33.5f, 17f, 26.5f);
        } else {
            float[][] slots = new float[][]{
                    {4f, 4f}, {33.5f, 4f}, {4f, 33.5f}, {33.5f, 33.5f}
            };
            for (int i = 0; i < visible && i < 4; i++) {
                drawCellPortrait(canvas, groupMembers.get(i), slots[i][0], slots[i][1], 26.5f);
            }
            if (groupTotalCount > visible) {
                int extra = groupTotalCount - visible;
                rect.set(33.5f, 33.5f, 60f, 60f);
                fill(canvas, 0xFF6854F7, 255);
                canvas.drawRoundRect(rect, 8f, 8f, fillPaint);
                textPaint.setColor(0xFFF4F6FF);
                textPaint.setTextSize(11.5f);
                Paint.FontMetrics fm = textPaint.getFontMetrics();
                float cy = 46.75f - (fm.ascent + fm.descent) * 0.5f;
                canvas.drawText("+" + extra, 46.75f, cy, textPaint);
            }
        }

        stroke(0xFF344585, 1.5f);
        rect.set(0.75f, 0.75f, 63.25f, 63.25f);
        canvas.drawRoundRect(rect, 18f, 18f, strokePaint);
    }

    private void drawCellPortrait(Canvas canvas, Models.RoleItem member, float x, float y, float cellSize) {
        canvas.save();
        canvas.translate(x, y);
        float s = cellSize / 64f;
        canvas.scale(s, s);
        String key = member != null ? resolveArtKey(member.id, member.avatar) : "lead";
        String glyph = (member != null && !member.name.isEmpty()) ? member.name.substring(0, 1) : "✦";
        drawRolePortrait(canvas, key, member != null ? member.id : "m", glyph, false);
        canvas.restore();
    }

    private void drawRolePortrait(Canvas canvas, String key, String seed, String glyph, boolean outerRing) {
        if (key == null) {
            drawCustomFallback(canvas, seed, glyph, outerRing);
            return;
        }
        clipPath.reset();
        rect.set(0.6f, 0.6f, 63.4f, 63.4f);
        clipPath.addRoundRect(rect, 18f, 18f, Path.Direction.CW);
        canvas.save();
        canvas.clipPath(clipPath);

        switch (key) {
            case "lead":
                drawLead(canvas);
                break;
            case "pal":
                drawPal(canvas);
                break;
            case "research":
                drawResearch(canvas);
                break;
            case "builder":
                drawBuilder(canvas);
                break;
            case "verifier":
                drawVerifier(canvas);
                break;
            case "planner":
                drawPlanner(canvas);
                break;
            case "writer":
                drawWriter(canvas);
                break;
            case "companion":
                drawCompanionRabbit(canvas);
                break;
            case "companion2":
                drawCompanionPuppy(canvas);
                break;
            default:
                canvas.restore();
                drawCustomFallback(canvas, seed, glyph, outerRing);
                return;
        }
        canvas.restore();

        if (outerRing) {
            stroke(ringColorForKey(key), 1.4f);
            rect.set(0.7f, 0.7f, 63.3f, 63.3f);
            canvas.drawRoundRect(rect, 18f, 18f, strokePaint);
        }
    }

    private void drawCustomFallback(Canvas canvas, String seed, String glyph, boolean outerRing) {
        int h = 0;
        String s = seed != null ? seed : "role";
        for (int i = 0; i < s.length(); i++) {
            h = h * 31 + s.charAt(i);
        }
        int idx = (h & 0x7fffffff) % CUSTOM_TONES.length;
        int[] tone = CUSTOM_TONES[idx];

        rect.set(0.6f, 0.6f, 63.4f, 63.4f);
        fill(canvas, tone[0], 255);
        canvas.drawRoundRect(rect, 18f, 18f, fillPaint);

        if (outerRing) {
            stroke(tone[1], 1.5f);
            canvas.drawRoundRect(rect, 18f, 18f, strokePaint);
        }
        textPaint.setColor(tone[2]);
        textPaint.setTextSize(28f);
        Paint.FontMetrics fm = textPaint.getFontMetrics();
        float cy = 32f - (fm.ascent + fm.descent) * 0.5f;
        canvas.drawText(glyph != null && !glyph.isEmpty() ? glyph : "✦", 32f, cy, textPaint);
    }

    // 1. 总管 lead（星云紫靛礼服柴犬/狐狸 + 星芒金领结）
    private void drawLead(Canvas c) {
        bgRect(c, 0xFF1C1738);
        circle(c, 32f, 35f, 22f, 0xFF28214F);

        triangle(c, 13f, 13f, 26f, 23f, 15f, 33f, 0xFFD96B38);
        triangle(c, 16f, 17f, 23f, 23f, 17f, 29f, 0xFF261E35);
        triangle(c, 51f, 13f, 38f, 23f, 49f, 33f, 0xFFD96B38);
        triangle(c, 48f, 17f, 41f, 23f, 47f, 29f, 0xFF261E35);

        // 星云紫靛西装领口
        path.reset();
        path.moveTo(18f, 54f);
        path.cubicTo(19f, 46f, 25f, 43f, 32f, 43f);
        path.cubicTo(39f, 43f, 45f, 46f, 46f, 54f);
        path.close();
        fill(c, 0xFF5B4CF5, 255);
        c.drawPath(path, fillPaint);

        // 星芒金领结
        triangle(c, 27f, 44f, 32f, 50f, 37f, 44f, 0xFFFBBF24);

        oval(c, 32f, 33f, 18f, 15.5f, 0xFFE27442);

        path.reset();
        path.moveTo(15f, 35f);
        path.cubicTo(18f, 31f, 24f, 31f, 32f, 38f);
        path.cubicTo(40f, 31f, 46f, 31f, 49f, 35f);
        path.cubicTo(47f, 44f, 40f, 48.5f, 32f, 48.5f);
        path.cubicTo(24f, 48.5f, 17f, 44f, 15f, 35f);
        path.close();
        fill(c, 0xFFFFF8F2, 255);
        c.drawPath(path, fillPaint);

        oval(c, 25f, 31.5f, 2.3f, 2.8f, 0xFF1F1A2C);
        oval(c, 39f, 31.5f, 2.3f, 2.8f, 0xFF1F1A2C);
        circle(c, 25.8f, 30.5f, 0.8f, 0xFFFFFFFF);
        circle(c, 39.8f, 30.5f, 0.8f, 0xFFFFFFFF);
        oval(c, 32f, 38f, 3f, 2.2f, 0xFF1F1A2C);
        quadStroke(c, 29.2f, 41.5f, 32f, 43.6f, 34.8f, 41.5f, 0xFF5A3928, 1.8f);
    }

    // 2. 小伴 pal（星河冰蓝精灵，零青绿）
    private void drawPal(Canvas c) {
        bgRect(c, 0xFF10203F);
        circle(c, 32f, 34f, 22f, 0xFF19315E);

        // 两侧星翼耳
        path.reset();
        path.moveTo(9f, 30f);
        path.cubicTo(8f, 23f, 14f, 20f, 18f, 25f);
        path.cubicTo(16f, 31f, 12f, 34f, 9f, 30f);
        path.close();
        fill(c, 0xFF3B82F6, 255);
        c.drawPath(path, fillPaint);

        path.reset();
        path.moveTo(55f, 30f);
        path.cubicTo(56f, 23f, 50f, 20f, 46f, 25f);
        path.cubicTo(48f, 31f, 52f, 34f, 55f, 30f);
        path.close();
        c.drawPath(path, fillPaint);

        // 头顶星芒冠羽
        path.reset();
        path.moveTo(28f, 13f);
        path.cubicTo(30f, 9f, 35f, 9f, 36f, 14f);
        path.cubicTo(34f, 16f, 30f, 16f, 28f, 13f);
        path.close();
        fill(c, 0xFF7DD3FC, 255);
        c.drawPath(path, fillPaint);

        rrect(c, 14f, 15f, 50f, 50f, 17.5f, 0xFF38BDF8);
        rrect(c, 17.5f, 21f, 46.5f, 46.5f, 13.5f, 0xFFF2F7FF);

        ovalAlpha(c, 22.5f, 36f, 3f, 1.8f, 0xFFC084FC, 140);
        ovalAlpha(c, 41.5f, 36f, 3f, 1.8f, 0xFFC084FC, 140);

        rrect(c, 23.5f, 29f, 27.5f, 34.6f, 2f, 0xFF162044);
        rrect(c, 36.5f, 29f, 40.5f, 34.6f, 2f, 0xFF162044);
        circle(c, 24.8f, 30.5f, 0.9f, 0xFFFFFFFF);
        circle(c, 37.8f, 30.5f, 0.9f, 0xFFFFFFFF);

        quadStroke(c, 28.8f, 37.2f, 32f, 40f, 35.2f, 37.2f, 0xFF284B8C, 2f);

        path.reset();
        path.moveTo(22f, 50f);
        path.cubicTo(25f, 46.5f, 39f, 46.5f, 42f, 50f);
        stroke(0xFF7C5CFF, 3f);
        c.drawPath(path, strokePaint);
    }

    // 3. 调研员 research（星芒金镜框猫头鹰）
    private void drawResearch(Canvas c) {
        bgRect(c, 0xFF1D1A33);
        circle(c, 32f, 35f, 21f, 0xFF2A2447);
        oval(c, 32f, 35f, 17.5f, 18f, 0xFF8E5B32);

        triangle(c, 16f, 19f, 25f, 24f, 19f, 28f, 0xFF6E4320);
        triangle(c, 48f, 19f, 39f, 24f, 45f, 28f, 0xFF6E4320);

        circle(c, 25f, 32f, 7.5f, 0xFFFFF9F0);
        circle(c, 39f, 32f, 7.5f, 0xFFFFF9F0);

        path.reset();
        path.moveTo(24f, 43f);
        path.cubicTo(27f, 40f, 37f, 40f, 40f, 43f);
        path.cubicTo(39f, 49f, 35f, 52f, 32f, 52f);
        path.cubicTo(29f, 52f, 25f, 49f, 24f, 43f);
        path.close();
        fill(c, 0xFFF2DEC2, 255);
        c.drawPath(path, fillPaint);

        stroke(0xFFFBBF24, 2f);
        c.drawCircle(25f, 32f, 7.2f, strokePaint);
        c.drawCircle(39f, 32f, 7.2f, strokePaint);
        stroke(0xFFFBBF24, 2.4f);
        c.drawLine(31.5f, 31.5f, 32.5f, 31.5f, strokePaint);

        circle(c, 25f, 32f, 2.5f, 0xFF231D18);
        circle(c, 39f, 32f, 2.5f, 0xFF231D18);
        circle(c, 25.8f, 31.1f, 0.8f, 0xFFFFFFFF);
        circle(c, 39.8f, 31.1f, 0.8f, 0xFFFFFFFF);
        triangle(c, 29.5f, 37.5f, 32f, 41.5f, 34.5f, 37.5f, 0xFFF59E0B);
    }

    // 4. 实施员 builder（星云紫安全帽海狸熊，零绿色）
    private void drawBuilder(Canvas c) {
        bgRect(c, 0xFF1A1D3B);
        circle(c, 18.5f, 20.5f, 6.2f, 0xFF784B2A);
        circle(c, 18.5f, 20.5f, 3.2f, 0xFFC99B74);
        circle(c, 45.5f, 20.5f, 6.2f, 0xFF784B2A);
        circle(c, 45.5f, 20.5f, 3.2f, 0xFFC99B74);

        oval(c, 32f, 35.5f, 18f, 16.5f, 0xFF7E4F2D);

        // 星云紫工装帽
        path.reset();
        path.moveTo(18f, 23f);
        path.cubicTo(21f, 16f, 43f, 16f, 46f, 23f);
        path.lineTo(49f, 25f);
        path.lineTo(15f, 25f);
        path.close();
        fill(c, 0xFF7C5CFF, 255);
        c.drawPath(path, fillPaint);

        rrect(c, 28f, 18.5f, 36f, 21.5f, 1.5f, 0xFFE0E7FF);
        oval(c, 32f, 39.5f, 8.5f, 7f, 0xFFF2DEC9);
        circle(c, 24.5f, 32f, 2.3f, 0xFF211A15);
        circle(c, 39.5f, 32f, 2.3f, 0xFF211A15);
        oval(c, 32f, 37f, 3.2f, 2.3f, 0xFF2A1E17);
        quadStroke(c, 29f, 41.2f, 32f, 43.2f, 35f, 41.2f, 0xFF4D3220, 1.8f);
    }

    // 5. 验证员 verifier（星河冰蓝单边镜片熊猫，零绿色）
    private void drawVerifier(Canvas c) {
        bgRect(c, 0xFF141E3B);
        circle(c, 18.5f, 20f, 6f, 0xFF0A0F22);
        circle(c, 45.5f, 20f, 6f, 0xFF0A0F22);

        oval(c, 32f, 35f, 18f, 16.5f, 0xFFF5F8FF);
        stroke(0xFFC7D2FE, 1.4f);
        rect.set(14f, 18.5f, 50f, 51.5f);
        c.drawOval(rect, strokePaint);

        c.save();
        c.rotate(-14f, 24.2f, 33f);
        oval(c, 24.2f, 33f, 5f, 4.2f, 0xFF161D36);
        c.restore();

        c.save();
        c.rotate(14f, 39.8f, 33f);
        oval(c, 39.8f, 33f, 5f, 4.2f, 0xFF161D36);
        c.restore();

        circle(c, 24.6f, 32.6f, 1.8f, 0xFFFFFFFF);
        circle(c, 39.4f, 32.6f, 1.8f, 0xFFFFFFFF);

        // 星河冰蓝检验镜片
        stroke(0xFF38BDF8, 2.0f);
        c.drawCircle(39.8f, 33f, 6.8f, strokePaint);

        oval(c, 32f, 38.5f, 2.8f, 2f, 0xFF161D36);
        quadStroke(c, 29.2f, 42.2f, 32f, 44f, 34.8f, 42.2f, 0xFF161D36, 1.7f);

        path.reset();
        path.moveTo(22f, 51f);
        path.cubicTo(25f, 47.5f, 39f, 47.5f, 42f, 51f);
        stroke(0xFF38BDF8, 3f);
        c.drawPath(path, strokePaint);
    }

    // 6. 拆解员 planner（星芒紫金领结企鹅）
    private void drawPlanner(Canvas c) {
        bgRect(c, 0xFF151C3A);
        oval(c, 32f, 35f, 17f, 18.5f, 0xFF283566);

        path.reset();
        path.moveTo(20f, 33f);
        path.cubicTo(20f, 25f, 25f, 22f, 29f, 26f);
        path.lineTo(32f, 29f);
        path.lineTo(35f, 26f);
        path.cubicTo(39f, 22f, 44f, 25f, 44f, 33f);
        path.cubicTo(44f, 44f, 39f, 50f, 32f, 50f);
        path.cubicTo(25f, 50f, 20f, 44f, 20f, 33f);
        path.close();
        fill(c, 0xFFF4F6FF, 255);
        c.drawPath(path, fillPaint);

        circle(c, 25.5f, 31.5f, 2.2f, 0xFF161D38);
        circle(c, 38.5f, 31.5f, 2.2f, 0xFF161D38);

        path.reset();
        path.moveTo(28f, 35.5f);
        path.lineTo(32f, 39.5f);
        path.lineTo(36f, 35.5f);
        path.quadTo(32f, 34f, 28f, 35.5f);
        path.close();
        fill(c, 0xFFF59E0B, 255);
        c.drawPath(path, fillPaint);

        triangle(c, 26f, 47f, 32f, 49.5f, 26f, 52f, 0xFFC084FC);
        triangle(c, 38f, 47f, 32f, 49.5f, 38f, 52f, 0xFFC084FC);
        circle(c, 32f, 49.5f, 1.8f, 0xFFFCD34D);
    }

    // 7. 撰稿员 writer（星云紫项圈金铃铛猫咪，零绿色）
    private void drawWriter(Canvas c) {
        bgRect(c, 0xFF211938);
        triangle(c, 15f, 15f, 26f, 22f, 16f, 32f, 0xFFE39242);
        triangle(c, 17.5f, 18.5f, 23.5f, 22.5f, 18f, 28f, 0xFFF8C8B8);
        triangle(c, 49f, 15f, 38f, 22f, 48f, 32f, 0xFFE39242);
        triangle(c, 46.5f, 18.5f, 40.5f, 22.5f, 46f, 28f, 0xFFF8C8B8);

        oval(c, 32f, 35f, 17.5f, 15f, 0xFFE89A49);

        stroke(0xFFB5651D, 1.8f);
        c.drawLine(29f, 21f, 29f, 25f, strokePaint);
        c.drawLine(32f, 20f, 32f, 25f, strokePaint);
        c.drawLine(35f, 21f, 35f, 25f, strokePaint);

        oval(c, 32f, 39f, 11f, 8.5f, 0xFFFFF9F2);
        circle(c, 25f, 33f, 2.3f, 0xFF2A211B);
        circle(c, 39f, 33f, 2.3f, 0xFF2A211B);
        triangle(c, 30.2f, 37f, 32f, 39f, 33.8f, 37f, 0xFFD97264);
        quadStroke(c, 28.5f, 40.5f, 32f, 42.6f, 35.5f, 40.5f, 0xFF6E472B, 1.6f);

        stroke(0xFFD6A374, 1.3f);
        c.drawLine(13f, 35f, 19f, 35f, strokePaint);
        c.drawLine(13f, 38.5f, 19f, 38.5f, strokePaint);
        c.drawLine(45f, 35f, 51f, 35f, strokePaint);
        c.drawLine(45f, 38.5f, 51f, 38.5f, strokePaint);

        // 星云紫项圈 + 星芒金铃铛
        stroke(0xFF7C5CFF, 3f);
        c.drawLine(23f, 49.5f, 41f, 49.5f, strokePaint);
        circle(c, 32f, 50f, 2.4f, 0xFFFBBF24);
    }

    // 8. 聊天搭子 companion（星夜白兔）
    private void drawCompanionRabbit(Canvas c) {
        bgRect(c, 0xFF231836);

        c.save();
        c.rotate(-6f, 20f, 9f);
        rrect(c, 20f, 9f, 28.5f, 29f, 4.2f, 0xFFF8F7FF);
        stroke(0xFFC4B5FD, 1.2f);
        rect.set(20f, 9f, 28.5f, 29f);
        c.drawRoundRect(rect, 4.2f, 4.2f, strokePaint);
        rrect(c, 22.3f, 12.5f, 26.3f, 25.5f, 2f, 0xFFF0ABFC);
        c.restore();

        c.save();
        c.rotate(6f, 35.5f, 9f);
        rrect(c, 35.5f, 9f, 44f, 29f, 4.2f, 0xFFF8F7FF);
        stroke(0xFFC4B5FD, 1.2f);
        rect.set(35.5f, 9f, 44f, 29f);
        c.drawRoundRect(rect, 4.2f, 4.2f, strokePaint);
        rrect(c, 37.7f, 12.5f, 41.7f, 25.5f, 2f, 0xFFF0ABFC);
        c.restore();

        oval(c, 32f, 38f, 16.5f, 14.5f, 0xFFF8F7FF);
        stroke(0xFFC4B5FD, 1.2f);
        rect.set(15.5f, 23.5f, 48.5f, 52.5f);
        c.drawOval(rect, strokePaint);

        ovalAlpha(c, 22.5f, 39.5f, 3f, 1.8f, 0xFFF0ABFC, 180);
        ovalAlpha(c, 41.5f, 39.5f, 3f, 1.8f, 0xFFF0ABFC, 180);

        circle(c, 25.5f, 35.5f, 2.2f, 0xFF241B35);
        circle(c, 38.5f, 35.5f, 2.2f, 0xFF241B35);
        oval(c, 32f, 39f, 2.1f, 1.5f, 0xFFE879F9);
        quadStroke(c, 29.2f, 42f, 32f, 44.2f, 34.8f, 42f, 0xFF583D72, 1.6f);
    }

    // 9. 灵感搭子 companion2（星芒金毛小狗）
    private void drawCompanionPuppy(Canvas c) {
        bgRect(c, 0xFF221C32);

        path.reset();
        path.moveTo(12f, 27f);
        path.cubicTo(11f, 19f, 18f, 17f, 22f, 22f);
        path.lineTo(20f, 37f);
        path.cubicTo(15f, 37f, 12.5f, 33f, 12f, 27f);
        path.close();
        fill(c, 0xFFB57432, 255);
        c.drawPath(path, fillPaint);

        path.reset();
        path.moveTo(52f, 27f);
        path.cubicTo(53f, 19f, 46f, 17f, 42f, 22f);
        path.lineTo(44f, 37f);
        path.cubicTo(49f, 37f, 51.5f, 33f, 52f, 27f);
        path.close();
        c.drawPath(path, fillPaint);

        oval(c, 32f, 35.5f, 16f, 15f, 0xFFE5AA63);
        ovalAlpha(c, 26f, 32f, 4.8f, 5.5f, 0xFFCA8942, 115);
        oval(c, 32f, 40.5f, 8.5f, 6.8f, 0xFFFFF9EF);

        circle(c, 25.5f, 33f, 2.3f, 0xFF261E17);
        circle(c, 38.5f, 33f, 2.3f, 0xFF261E17);
        circle(c, 26.3f, 32.1f, 0.8f, 0xFFFFFFFF);
        circle(c, 39.3f, 32.1f, 0.8f, 0xFFFFFFFF);
        oval(c, 32f, 38f, 3f, 2.2f, 0xFF2B2017);
        quadStroke(c, 29f, 42f, 32f, 44.4f, 35f, 42f, 0xFF5C3E22, 1.8f);
    }

    private void bgRect(Canvas c, int color) {
        rect.set(0f, 0f, 64f, 64f);
        fill(c, color, 255);
        c.drawRect(rect, fillPaint);
    }

    private void fill(Canvas ignored, int rgb, int alpha) {
        fillPaint.setColor((rgb & 0x00FFFFFF) | ((alpha & 0xFF) << 24));
    }

    private void stroke(int argb, float width) {
        strokePaint.setColor(argb);
        strokePaint.setStrokeWidth(width);
    }

    private void circle(Canvas c, float cx, float cy, float r, int color) {
        fill(c, color, 255);
        c.drawCircle(cx, cy, r, fillPaint);
    }

    private void oval(Canvas c, float cx, float cy, float rx, float ry, int color) {
        fill(c, color, 255);
        rect.set(cx - rx, cy - ry, cx + rx, cy + ry);
        c.drawOval(rect, fillPaint);
    }

    private void ovalAlpha(Canvas c, float cx, float cy, float rx, float ry, int color, int alpha) {
        fill(c, color, alpha);
        rect.set(cx - rx, cy - ry, cx + rx, cy + ry);
        c.drawOval(rect, fillPaint);
    }

    private void rrect(Canvas c, float l, float t, float r, float b, float radius, int color) {
        fill(c, color, 255);
        rect.set(l, t, r, b);
        c.drawRoundRect(rect, radius, radius, fillPaint);
    }

    private void triangle(Canvas c, float x1, float y1, float x2, float y2, float x3, float y3, int color) {
        path.reset();
        path.moveTo(x1, y1);
        path.lineTo(x2, y2);
        path.lineTo(x3, y3);
        path.close();
        fill(c, color, 255);
        c.drawPath(path, fillPaint);
    }

    private void quadStroke(Canvas c, float x1, float y1, float cx, float cy, float x2, float y2, int color, float w) {
        path.reset();
        path.moveTo(x1, y1);
        path.quadTo(cx, cy, x2, y2);
        stroke(color, w);
        c.drawPath(path, strokePaint);
    }
}
