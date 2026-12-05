<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { useThemeStore, type ThemeColor, type ThemeMode } from '@/stores/theme'
import { usePreferencesStore, PAGE_SIZE_ALL, PAGE_SIZE_OPTIONS } from '@/stores/preferences'
import { setLocale, type AppLocale } from '@/locales'
import AuthorizationSettingsCard from '@/components/business/AuthorizationSettingsCard.vue'
import SecuritySettingsCard from '@/components/business/SecuritySettingsCard.vue'
import SiteSettingsCard from '@/components/business/SiteSettingsCard.vue'
import PlatformBackupCard from '@/components/business/PlatformBackupCard.vue'
import GlobalVariablesCard from '@/components/business/GlobalVariablesCard.vue'
import { preferencesSyncError, retryPreferencesSync } from '@/composables/useAccountPreferences'
import { useAuthStore } from '@/stores/auth'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import { useMobileLayout } from '@/composables/useMobileLayout'

const { t, locale } = useI18n()
const auth = useAuthStore()
const theme = useThemeStore()
const prefs = usePreferencesStore()

/**
 * 手机布局判定（0.20.0 移动端适配，任务 S15）。
 *
 * ⚠️ 与 UnoCSS 的 `mobile:` 变体同源（`utils/mobile-breakpoint.ts`）：
 * 这张页面的开关 / 输入要按手机的触控目标尺寸重排，
 * 而那些尺寸写在**子组件的 scoped 样式**里——那里够不到这里的类名，
 * 所以两边各按自己的方式取同一个判定（JS 侧 `isMobile`、CSS 侧 `mobile:` 变体）。
 */
const isMobile = useMobileLayout()

const themeModes: { value: ThemeMode; label: string }[] = [
  { value: 'light', label: 'theme.mode.light' },
  { value: 'dark', label: 'theme.mode.dark' },
  { value: 'system', label: 'theme.mode.system' }
]

const themeColors: { value: ThemeColor; label: string; swatch: string }[] = [
  { value: 'blue', label: 'theme.color.blue', swatch: 'bg-[rgb(64_158_255)]' },
  { value: 'green', label: 'theme.color.green', swatch: 'bg-[rgb(46_156_86)]' },
  { value: 'purple', label: 'theme.color.purple', swatch: 'bg-[rgb(122_64_184)]' }
]

/**
 * 语言选项。
 *
 * 标签是各语言的**自称**，不走 i18n：把「简体中文」翻译成 "Chinese" 会让中文用户
 * 在英文界面里找不到自己的语言，而这类语言选择器在所有产品里都是自称。
 */
const locales: { value: AppLocale; label: string }[] = [
  { value: 'zh-CN', label: '简体中文' },
  { value: 'en-US', label: 'English' }
]

function onLocaleChange(next: AppLocale) {
  setLocale(next)
}
</script>

<template>
  <div class="settings-page" :class="{ 'is-mobile': isMobile }">
    <PageHeader icon="i-carbon-settings-adjust" :title="t('settings.title')" :subtitle="t('settings.subtitle')" narrow />

    <!--
      单栏卡片式布局（桌面与手机同源）。
      ⚠️ **卡片内部需要二维滚动的内容**（变量表的宽列）由它自己的表格容器滚动，
      不让页面出现横向滚动条——横向溢出是 0.20.0 的硬验收项。
    -->
    <div class="max-w-3xl space-y-4">
      <div v-if="preferencesSyncError" class="flex items-center gap-3" role="status">
        <span>{{ t('settings.preferencesSyncError') }}</span>
        <el-button @click="retryPreferencesSync">{{ t('settings.preferencesSyncRetry') }}</el-button>
      </div>
      <AuthorizationSettingsCard v-if="auth.isAdmin" />
      <SecuritySettingsCard />
      <SiteSettingsCard v-if="auth.hasPermission('platform.settings.write')" />
      <PlatformBackupCard v-if="auth.hasPermission('platform.backup')" />
      <!--
        全局变量（0.15.0）。门控用 `variable.read` 而不是 `isAdmin`：
        权限是后端契约，角色是数据——自定义角色同样可以带全部权限。
      -->
      <GlobalVariablesCard v-if="auth.hasPermission('variable.read')" />
      <!-- 外观 -->
      <SectionCard :title="t('settings.appearance')">
        <div class="space-y-5">
          <div class="flex items-center justify-between gap-4 flex-wrap">
            <span class="text-sm text-content-body">{{ t('theme.mode.title') }}</span>
            <el-radio-group
              :model-value="theme.mode"
              size="small"
              @update:model-value="(v: any) => theme.setMode(v as ThemeMode)"
            >
              <el-radio-button v-for="m in themeModes" :key="m.value" :value="m.value">
                {{ t(m.label) }}
              </el-radio-button>
            </el-radio-group>
          </div>

          <div class="flex items-center justify-between gap-4 flex-wrap">
            <span class="text-sm text-content-body">{{ t('theme.color.title') }}</span>
            <!-- 色板选择比单选按钮更直观 -->
            <div class="flex items-center gap-2 flex-wrap">
              <button
                v-for="c in themeColors"
                :key="c.value"
                class="flex items-center gap-2 rounded-full pl-1.5 pr-3 py-1 transition-all duration-200 mobile:min-h-11"
                :class="[
                  theme.color === c.value
                    ? 'bg-brand-500/12 ring-1 ring-brand-500/30'
                    : 'ring-1 ring-line-subtle hover:ring-line-strong'
                ]"
                @click="theme.setColor(c.value)"
              >
                <span class="w-5 h-5 rounded-full transition-transform duration-200" :class="c.swatch" />
                <span class="text-xs text-content-body">{{ t(c.label) }}</span>
              </button>
            </div>
          </div>
        </div>
      </SectionCard>

      <!-- 语言 -->
      <SectionCard :title="t('settings.locale')">
        <div class="flex items-center justify-between gap-4 flex-wrap">
          <span class="text-sm text-content-body">{{ t('settings.language') }}</span>
          <!--
            下拉框而不是并排单选：语言是「选一个」的封闭集合，选项文字长短不一
            （简体中文 / English），并排按钮会把右侧撑成一块不对称的按钮组；
            下拉框宽度固定，将来加语种也不用重排布局。

            ⚠️ 宽度必须写 `!w-40`：Element Plus 把 `.el-select` 的宽度写死成
            `var(--el-select-width)`（默认 100%），而它的样式表排在 UnoCSS **之后**，
            同特异度下它赢——`w-40` 会被**静默吃掉**，下拉框撑满整行，
            「界面语言」标签与下拉框因此被挤到两行。
          -->
          <el-select
            :model-value="locale"
            size="small"
            class="!w-40"
            @update:model-value="(v: any) => onLocaleChange(v as AppLocale)"
          >
            <el-option
              v-for="item in locales"
              :key="item.value"
              :value="item.value"
              :label="item.label"
            />
          </el-select>
        </div>
      </SectionCard>

      <!-- 列表偏好 -->
      <SectionCard :title="t('settings.list')">
        <div class="flex items-center justify-between gap-4 flex-wrap">
          <span class="text-sm text-content-body">{{ t('settings.pageSize') }}</span>
          <el-radio-group
            :model-value="prefs.pageSize"
            size="small"
            @update:model-value="(v: any) => prefs.setPageSize(v as number)"
          >
            <el-radio-button v-for="n in PAGE_SIZE_OPTIONS" :key="n" :value="n">
              {{ n }}
            </el-radio-button>
            <!-- 与列表页的每页条数下拉是同一个值（同一个 store），故这里也提供「全部」 -->
            <el-radio-button :value="PAGE_SIZE_ALL">{{ t('common.pageSizeAll') }}</el-radio-button>
          </el-radio-group>
        </div>
        <p class="mt-3 text-xs text-content-faint">
          {{ t('settings.pageSizeHint') }}
        </p>
      </SectionCard>

      <!--
        实时更新（0.5.0）。

        三个开关**互相独立**、默认全开：
        - 容器列表实时刷新：容器一停 / 一死就立刻刷新列表
        - 容器详情页指标：订阅资源采样
        - 铃铛通知：容器异常退出时弹提示

        独立而不是一个总开关，是因为它们的代价不同：指标订阅会占一条到守护进程的长连接，
        列表刷新几乎没有成本，通知则会产生 toast 打扰。
      -->
      <SectionCard :title="t('settings.realtime')" :description="t('settings.realtimeHint')">
        <div class="space-y-4">
          <div class="flex items-center justify-between gap-4 flex-wrap">
            <span class="text-sm text-content-body">{{ t('settings.realtimeContainers') }}</span>
            <el-switch v-model="prefs.realtimeContainers" />
          </div>

          <div class="flex items-center justify-between gap-4 flex-wrap">
            <span class="text-sm text-content-body">{{ t('settings.realtimeStats') }}</span>
            <el-switch v-model="prefs.realtimeStats" />
          </div>

          <div class="flex items-center justify-between gap-4 flex-wrap">
            <span class="text-sm text-content-body">{{ t('settings.realtimeNotifications') }}</span>
            <el-switch v-model="prefs.realtimeNotifications" />
          </div>
        </div>
      </SectionCard>
    </div>
  </div>
</template>

<style scoped>
/*
  手机上的控件尺寸（0.20.0 移动端适配，任务 S15）。

  ⚠️ 为什么在这里改，而不是在 `styles/main.css` 里：
  全局窄屏块只能改**通用**控件，而这张页面要改的是「标签 + 控件」这一行
  的排布——那是页面自己的布局。全局块一旦开始管页面级排布，
  别的页面会跟着被改。

  ⚠️ 为什么用 `.is-mobile` 而不是再写一份媒体查询：
  「是不是手机」已经由 JS 用同一个媒体查询（`utils/mobile-breakpoint.ts`）判过了
  （`isMobile`）。在这里再写一份媒体查询，就多出一处可能漂移的副本，
  而漂移的后果是「手机壳配桌面尺寸」。
*/
.settings-page.is-mobile :deep(.el-switch) {
  height: 44px;
}
.settings-page.is-mobile :deep(.el-input__wrapper),
.settings-page.is-mobile :deep(.el-select__wrapper) {
  min-height: 44px;
}
.settings-page.is-mobile :deep(.el-input-number .el-input__wrapper) {
  min-height: 44px;
}
/*
  单选按钮组在手机上要能**换行**：
  「每页条数」有 5 个档位（10 / 20 / 50 / 100 / 全部），
  硬塞进 390px 会把最后一个挤到屏幕外。
*/
.settings-page.is-mobile :deep(.el-radio-group) {
  flex-wrap: wrap;
}
/*
  按钮在手机上要 ≥ 44px 高。
  ⚠️ **不要用 `height`**：`size="small"` 的按钮有自己的行高与内边距，
  硬写 `height` 会把文字挤偏；`min-height` 只抬下限。
*/
.settings-page.is-mobile :deep(.el-button) {
  min-height: 44px;
}
/*
  单选行（不是单选按钮组）：EP 的 `.el-radio` 高度由里面的圆点决定，
  只有 32px ⇒ 手指点「未分配的容器继承主机权限」这行文字时命中区偏矮。
*/
.settings-page.is-mobile :deep(.el-radio) {
  min-height: 44px;
  align-items: center;
}
/*
  开关：Element Plus 的轨道宽固定 40px（旋钮位移也是写死的），
  所以不能改宽度，改成**外扩命中区**：
  `.el-switch` 是 `position: relative`，伪元素向左右各扩 2px ⇒ 44×44，
  视觉完全不变。
*/
.settings-page.is-mobile :deep(.el-switch)::after {
  content: '';
  position: absolute;
  inset: 0 -2px;
}
.settings-page.is-mobile :deep(.el-radio-button__inner) {
  display: inline-flex;
  min-height: 44px;
  align-items: center;
}
</style>
