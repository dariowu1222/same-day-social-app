import { useEffect, useRef, useState } from 'react'
import { Mail } from 'lucide-react'
import { SocialLogin } from '@capgo/capacitor-social-login'
import { ensureSocialInit, GOOGLE_WEB_CLIENT_ID, FACEBOOK_APP_ID } from './googleAuth'
import {
  confirmRegistration,
  confirmPasswordReset,
  googleLogin,
  facebookLogin,
  loginAccount,
  registerAccount,
  requestPasswordReset,
  verifyPasswordReset,
  SOCIAL_CONSENT_REQUIRED,
  ACCOUNT_PENDING_DELETION,
  type ConsentAnswer,
} from './api'
import ConsentScreen, { TermsRow } from './ConsentScreen'
import BirthdayField from './BirthdayField'
import SyncHero from '../../shared/ui/SyncHero'
import { useIsDesktop } from '../../shared/hooks/useIsDesktop'
import { isAdultBirthday } from '../profile/profileUtils'
import type { DemoUser } from './types'
import type { LegalDoc } from './legalDocuments'
import { APP_VERSION_LABEL } from '../../shared/lib/appVersion'
import {
  AuthFrame,
  BrandLockup,
  AuthField,
  AuthNotice,
  FloatingField,
  PasswordStrength,
  PasswordHint,
  LegalModal,
  getForgotDescription,
  type ForgotStep,
  type HintState,
} from './AuthControls'

// 密碼規則的單一來源：提示小窗、欄位錯誤、送出前檢查都讀這一份，不會各寫各的。
// 內容必須與後端 AuthService.ValidatePassword 一致——兩邊不同步會變成前端放行、
// 後端退回，使用者只看得到一條講不清原因的錯誤。
const PASSWORD_RULES = [
  {
    label: '8 到 64 碼',
    error: '密碼需為 8 到 64 碼',
    test: (value: string) => value.length >= 8 && value.length <= 64,
  },
  {
    label: '英文與數字都要有',
    error: '密碼需同時包含英文與數字',
    test: (value: string) => /[A-Za-z]/.test(value) && /[0-9]/.test(value),
  },
]

function passwordRuleStates(value: string) {
  return PASSWORD_RULES.map((rule) => ({ label: rule.label, passed: rule.test(value) }))
}

/**
 * 使用者是否只是自己取消了社群登入。
 *
 * @capgo/capacitor-social-login 在 Android 與 iOS 都以 code 'USER_CANCELLED' 回報
 * （Android 是 GetCredentialCancellationException，iOS 是 ASWebAuthenticationSession
 * 的 canceledLogin 等）。關掉帳號選單是正常操作，不該當成錯誤顯示。
 */
function isUserCancelled(error: unknown): boolean {
  return (error as { code?: string } | null)?.code === 'USER_CANCELLED'
}

/**
 * 外掛丟出來的錯誤是英文的（例如 "Google Sign-In failed: ..."），
 * 測試者看不懂、也判斷不出能不能重試。包成中文，但把原文留在括號裡——
 * 回報問題時那段才是線索。
 */
function toAuthErrorMessage(error: unknown): string {
  if (!(error instanceof Error) || !error.message) {
    return '操作失敗，請稍後再試'
  }
  const raw = error.message
  if (/no credentials? available|nocredential/i.test(raw)) {
    return '這台裝置還沒有可用的 Google 帳號，請先在系統設定加入帳號，或改用 Email 登入'
  }
  if (/sign-?in failed/i.test(raw)) {
    const provider = /facebook/i.test(raw) ? 'Facebook' : 'Google'
    return `${provider} 登入失敗，請改用 Email 登入或稍後再試。（${raw}）`
  }
  return raw
}

/**
 * 「點一下浮出、過幾秒自己消失」的提示小窗狀態。
 *
 * leaving 是給淡出動畫用的中繼狀態；少了它就會直接閃不見。
 * 重新聚焦會重設計時器，所以反覆點欄位不會累積一堆 timeout。
 */
function useAutoHideHint(visibleMs = 5000, fadeMs = 300) {
  const [state, setState] = useState<HintState>('hidden')
  const timers = useRef<number[]>([])

  function clearTimers() {
    timers.current.forEach(clearTimeout)
    timers.current = []
  }

  function restartCountdown() {
    clearTimers()
    timers.current.push(
      window.setTimeout(() => setState('leaving'), visibleMs),
      window.setTimeout(() => setState('hidden'), visibleMs + fadeMs),
    )
  }

  // 元件卸載時收掉計時器，避免在已卸載的元件上 setState
  useEffect(() => () => timers.current.forEach(clearTimeout), [])

  return {
    state,
    show() {
      setState('shown')
      restartCountdown()
    },
    /**
     * 打字時把倒數往後推，小窗才不會在使用者正在輸入時消失——
     * 勾選清單最有用的時候正是他邊打邊看還差哪一項。
     * 已經收掉的就不再叫回來：每打一個字彈一次會很吵。
     */
    keepAlive() {
      if (state === 'hidden') {
        return
      }
      setState('shown')
      restartCountdown()
    },
    hide() {
      clearTimers()
      setState('hidden')
    },
  }
}

type AuthMode = 'welcome' | 'login' | 'forgot' | 'register' | 'socialConsent'
type RegisterStep = 'form' | 'verify'

type SocialProvider = 'google' | 'facebook'

/**
 * 第一次用社群帳號登入時，卡在「等使用者確認條款與年齡」的那一筆。
 *
 * credential 是 Google 的 idToken 或 Facebook 的 accessToken。只放在記憶體裡、
 * 不寫進任何儲存：使用者確認完，拿它加上同意與出生年月日再向後端送一次。
 * 憑證約一小時過期，放太久後端會退回「驗證失敗」，回上一頁重按一次就好。
 */
type PendingSocial = { provider: SocialProvider; credential: string }

const PROVIDER_NAME: Record<SocialProvider, string> = { google: 'Google', facebook: 'Facebook' }

/** 後端說這是新帳號、要先確認條款與年齡。這不是錯誤，是下一步。 */
function isConsentRequired(error: unknown): boolean {
  return (error as { code?: string } | null)?.code === SOCIAL_CONSENT_REQUIRED
}

/**
 * 帳號申請刪除還在 30 天寬限期內。也不是錯誤：問他要不要復原。
 * 後端只有在密碼（或社群憑證）對了之後才會回這個，所以不會洩漏帳號存不存在
 */
function pendingDeletionMessage(error: unknown): string | null {
  const e = error as { code?: string; message?: string } | null
  return e?.code === ACCOUNT_PENDING_DELETION ? (e.message || '你的帳號預定刪除') : null
}

/** 復原確認框：說明文字來自後端（帶預定刪除日期），按下復原就帶同一組憑證再送一次 */
type RestorePrompt = { message: string; restore: () => Promise<void> }

type Props = {
  onAuthenticated: (user: DemoUser, remember: boolean) => void
}

// 品牌圖示（官方配色），社群登入按鈕用
function GoogleIcon() {
  return (
    <svg width="22" height="22" viewBox="0 0 48 48" aria-hidden="true">
      <path fill="#4285F4" d="M45.12 24.5c0-1.56-.14-3.06-.4-4.5H24v8.51h11.84c-.51 2.75-2.06 5.08-4.39 6.64v5.52h7.11c4.16-3.83 6.56-9.47 6.56-16.17z" />
      <path fill="#34A853" d="M24 46c5.94 0 10.92-1.97 14.56-5.33l-7.11-5.52c-1.97 1.32-4.49 2.1-7.45 2.1-5.73 0-10.58-3.87-12.31-9.07H4.34v5.7C7.96 41.07 15.4 46 24 46z" />
      <path fill="#FBBC05" d="M11.69 28.18c-.44-1.32-.69-2.73-.69-4.18s.25-2.86.69-4.18v-5.7H4.34A21.98 21.98 0 0 0 2 24c0 3.55.85 6.91 2.34 9.88l7.35-5.7z" />
      <path fill="#EA4335" d="M24 10.75c3.23 0 6.13 1.11 8.41 3.29l6.31-6.31C34.91 4.18 29.93 2 24 2 15.4 2 7.96 6.93 4.34 14.12l7.35 5.7c1.73-5.2 6.58-9.07 12.31-9.07z" />
    </svg>
  )
}

// 圖示本身就是 Facebook 的藍。以前整顆按鈕是藍底，所以圖示畫成白的；
// 現在兩個社群登入長得一樣（白底），圖示換回品牌色才看得到。
function FacebookIcon() {
  return (
    <svg width="22" height="22" viewBox="0 0 24 24" aria-hidden="true">
      <path fill="#1877f2" d="M24 12.07C24 5.4 18.63 0 12 0S0 5.4 0 12.07c0 6.02 4.39 11.01 10.13 11.93v-8.44H7.08v-3.49h3.05V9.41c0-3.02 1.79-4.69 4.53-4.69 1.31 0 2.68.24 2.68.24v2.97h-1.51c-1.49 0-1.95.93-1.95 1.88v2.26h3.32l-.53 3.49h-2.79V24C19.61 23.08 24 18.09 24 12.07z" />
    </svg>
  )
}

export default function LoginPage({ onAuthenticated }: Props) {
  const [mode, setModeState] = useState<AuthMode>('welcome')
  const [optionsOpen, setOptionsOpen] = useState(false)
  // 歡迎頁那兩顆圓是不是已經合成愛心。比選單早一步變 true（先合，選單才升起來）。
  const [heroMerged, setHeroMerged] = useState(false)
  // 電腦版：滑鼠或鍵盤焦點在登入卡上時的預告（兩顆圓靠近、不合成）。手機版不用
  const [heroPeek, setHeroPeek] = useState(false)
  const isDesktop = useIsDesktop()
  const sheetTimer = useRef<number | undefined>(undefined)
  const [forgotStep, setForgotStep] = useState<ForgotStep>('account')
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [showPassword, setShowPassword] = useState(false)
  const [showRegisterPassword, setShowRegisterPassword] = useState(false)
  const [showNewPassword, setShowNewPassword] = useState(false)
  const [resetCode, setResetCode] = useState('')
  const [newPassword, setNewPassword] = useState('')
  const [confirmPassword, setConfirmPassword] = useState('')
  const [registerName, setRegisterName] = useState('')
  const [registerEmail, setRegisterEmail] = useState('')
  const [registerCode, setRegisterCode] = useState('')
  const [registerStep, setRegisterStep] = useState<RegisterStep>('form')
  const [birthday, setBirthday] = useState('')
  const [gender, setGender] = useState('PRIVATE')
  const [agreed, setAgreed] = useState(false)
  const [pendingSocial, setPendingSocial] = useState<PendingSocial | null>(null)
  const [restorePrompt, setRestorePrompt] = useState<RestorePrompt | null>(null)
  const [legalDoc, setLegalDoc] = useState<LegalDoc | null>(null)
  const [authMessage, setAuthMessage] = useState('')
  const [authError, setAuthError] = useState('')
  const [submitting, setSubmitting] = useState(false)
  const [rememberMe, setRememberMe] = useState(true)
  const [loginEmailError, setLoginEmailError] = useState('')
  const [registerEmailError, setRegisterEmailError] = useState('')
  const [confirmPasswordError, setConfirmPasswordError] = useState('')
  const [passwordError, setPasswordError] = useState('')
  const [registerNameError, setRegisterNameError] = useState('')
  const [newPasswordError, setNewPasswordError] = useState('')
  const registerPasswordHint = useAutoHideHint()
  const resetPasswordHint = useAutoHideHint()

  /**
   * 切換登入／註冊／忘記密碼畫面。
   *
   * 三個畫面共用同一組密碼欄位 state，不在切換時清掉的話，
   * 剛剛在註冊頁打到一半的密碼會原封不動出現在登入頁的密碼欄。
   * 切換點有八處，所以包成一個函式——真正的 setter 只在這裡用，
   * 日後新增入口照樣呼叫 setMode 就不會漏掉。
   */
  function setMode(next: AuthMode) {
    setModeState(next)
    // 離開歡迎頁再回來，兩顆圓要回到分開的樣子
    window.clearTimeout(sheetTimer.current)
    setHeroMerged(false)
    setPassword('')
    setConfirmPassword('')
    setNewPassword('')
    setPasswordError('')
    setConfirmPasswordError('')
    setNewPasswordError('')
  }

  /**
   * 歡迎頁按「開始」或「登入」：兩顆圓先合成愛心，選單才升上來。
   *
   * 中間隔 650ms：圓在 550ms 靠到一起，選單接著往上，愛心那一下跳動剛好落在
   * 選單升起的途中。再長就是讓人等動畫——這一頁每次登入都會經過。
   * 要求減少動態的人不等，直接開。
   */
  function startWelcome() {
    resetStatus()
    if (optionsOpen || heroMerged) return
    const reduce = window.matchMedia('(prefers-reduced-motion: reduce)').matches
    setHeroMerged(true)
    sheetTimer.current = window.setTimeout(() => setOptionsOpen(true), reduce ? 0 : 650)
  }

  /**
   * 電腦版按下任一登入方式：先合成愛心，再做那個動作（UI 電腦版規格 12.11）。
   * 電腦版的登入方式是常駐的，沒有「開始」可以按，不補這一下就永遠看不到愛心。
   * 等 0.6 秒讓兩顆圓先靠上（跟手機版按「開始」到選單升起差不多）；減少動態的人不等。
   * 手機版這些按鈕在選單裡，愛心早就合好了，直接做。
   * 社群登入傳 wait=false：網頁上是開彈出視窗，Safari 對「按下後多久才開」很嚴，
   * 延遲會被擋成 Failed to open popup。彈窗不會換掉頁面，合成跟開視窗同時開始就看得到。
   */
  function mergeThen(action: () => void, wait = true) {
    if (!isDesktop) { action(); return }
    const reduce = window.matchMedia('(prefers-reduced-motion: reduce)').matches
    setHeroMerged(true)
    window.clearTimeout(sheetTimer.current)
    if (!wait || reduce) { action(); return }
    sheetTimer.current = window.setTimeout(action, 600)
  }

  function previewHero(on: boolean) {
    if (!isDesktop) return
    if (on && window.matchMedia('(prefers-reduced-motion: reduce)').matches) return
    setHeroPeek(on)
  }

  function closeOptions() {
    window.clearTimeout(sheetTimer.current)
    setOptionsOpen(false)
    setHeroMerged(false)
  }

  function resetStatus() {
    setAuthMessage('')
    setAuthError('')
  }

  // 送出後的錯誤橫幅講的是「上一次送出」的結果；使用者一開始修改欄位，那條訊息就過期了。
  // 不清掉會讓人以為改了也沒用——這正是註冊看起來「卡死」的體感來源。
  function clearAuthError() {
    if (authError) setAuthError('')
  }

  function passwordRuleError(value: string): string {
    return PASSWORD_RULES.find((rule) => !rule.test(value))?.error ?? ''
  }

  function isValidEmail(value: string) {
    return /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(value)
  }

  // 與後端 ValidateRegister 的暱稱規則一致（2 到 20 個字）。
  // 先前前端只擋空白，1 個字要送到後端才被退回，錯誤還落在表單最底下。
  function nicknameRuleError(value: string): string {
    const trimmed = value.trim()
    return trimmed.length >= 2 && trimmed.length <= 20 ? '' : '暱稱需為 2 到 20 個字'
  }

  function handleRegisterNameChange(value: string) {
    setRegisterName(value)
    clearAuthError()
    if (registerNameError) setRegisterNameError(nicknameRuleError(value))
  }

  function handleEmailChange(value: string) {
    setEmail(value)
    if (loginEmailError) setLoginEmailError('')
  }

  function handleRegisterEmailChange(value: string) {
    setRegisterEmail(value)
    clearAuthError()
    if (registerEmailError) setRegisterEmailError('')
  }

  // 兩個密碼欄互相依賴，任一邊變動都要用「這次的新值」重新比對。
  // 先前只在離開確認密碼欄時檢查、且只有編輯確認密碼才清除錯誤，
  // 導致「先填確認密碼 → 再補完密碼」時，兩邊明明一致卻一直顯示不一致。
  function syncPasswordMatch(nextPassword: string, nextConfirm: string) {
    if (!nextConfirm) {
      setConfirmPasswordError('')
      return
    }
    setConfirmPasswordError(nextPassword === nextConfirm ? '' : '密碼不一致，請重新確認')
  }

  function handlePasswordChange(value: string) {
    setPassword(value)
    clearAuthError()
    registerPasswordHint.keepAlive()
    syncPasswordMatch(value, confirmPassword)
    // 只在「已經顯示錯誤」時即時重算，使用者一改好就立刻消失；
    // 還沒出錯就不要邊打邊唸，剛輸入第一個字元時長度本來就不足。
    if (passwordError) setPasswordError(passwordRuleError(value))
  }

  function handleConfirmPasswordChange(value: string) {
    setConfirmPassword(value)
    clearAuthError()
    syncPasswordMatch(password, value)
  }

  // 重設密碼那一步用的是 newPassword，但共用同一個「確認密碼」欄位
  function handleNewPasswordChange(value: string) {
    setNewPassword(value)
    clearAuthError()
    resetPasswordHint.keepAlive()
    syncPasswordMatch(value, confirmPassword)
    if (newPasswordError) setNewPasswordError(passwordRuleError(value))
  }

  function handleResetConfirmChange(value: string) {
    setConfirmPassword(value)
    clearAuthError()
    syncPasswordMatch(newPassword, value)
  }

  function openForgot() {
    resetStatus()
    setForgotStep('account')
    setMode('forgot')
  }

  async function runAuthAction(action: () => Promise<void>) {
    setSubmitting(true)
    resetStatus()
    try {
      await action()
    } catch (error) {
      // 使用者自己關掉 Google／Facebook 的帳號選單也會丟錯，
      // 但那是他的選擇不是失敗——跳紅字只會讓人以為程式壞了。
      if (isUserCancelled(error)) {
        return
      }
      setAuthError(toAuthErrorMessage(error))
    } finally {
      setSubmitting(false)
    }
  }

  async function submitLogin() {
    await runAuthAction(async () => {
      // 格式明顯不對就不用跑一趟後端，錯誤也標在 Email 欄而不是表單底部
      if (!isValidEmail(email)) {
        setLoginEmailError('請輸入有效的 Email 格式')
        throw new Error('請輸入有效的 Email 格式')
      }
      try {
        onAuthenticated(await loginAccount({ email, password }, rememberMe), rememberMe)
      } catch (error) {
        const message = pendingDeletionMessage(error)
        if (!message) throw error
        const credentials = { email, password }
        setRestorePrompt({
          message,
          restore: async () => onAuthenticated(await loginAccount({ ...credentials, restore: true }, rememberMe), rememberMe),
        })
      }
    })
  }

  // 社群登入：原生喚起 → 取得憑證（Google idToken / Facebook accessToken）→ 後端驗證後簽發 JWT。
  function handleSocialLogin(provider: 'google' | 'facebook') {
    if (provider === 'facebook') {
      if (!FACEBOOK_APP_ID) {
        setAuthMessage('')
        setAuthError('Facebook 登入尚未設定（缺少 App ID），請先用 Google 或 Email 登入')
        return
      }
      void runAuthAction(async () => {
        await ensureSocialInit()
        const res = await SocialLogin.login({ provider: 'facebook', options: { permissions: ['email', 'public_profile'] } })
        const accessToken = (res?.result as { accessToken?: { token?: string } } | undefined)?.accessToken?.token
        if (!accessToken) {
          throw new Error('沒有取得 Facebook 登入憑證，請再試一次')
        }
        await exchangeSocialCredential('facebook', accessToken)
      })
      return
    }

    if (!GOOGLE_WEB_CLIENT_ID) {
      setAuthMessage('')
      setAuthError('Google 登入尚未設定（缺少 Web Client ID），請先用 Email 登入')
      return
    }

    void runAuthAction(async () => {
      await ensureSocialInit()
      // 不傳 scopes：基本登入已含 email/profile，傳自訂 scopes 需改 MainActivity（外掛限制）
      const res = await SocialLogin.login({ provider: 'google', options: {} })
      const idToken = (res?.result as { idToken?: string } | undefined)?.idToken
      if (!idToken) {
        throw new Error('沒有取得 Google 登入憑證，請再試一次')
      }
      await exchangeSocialCredential('google', idToken)
    })
  }

  function sendSocialCredential(pending: PendingSocial, consent?: ConsentAnswer, restore?: boolean) {
    return pending.provider === 'google'
      ? googleLogin(pending.credential, rememberMe, consent, restore)
      : facebookLogin(pending.credential, rememberMe, consent, restore)
  }

  /**
   * 拿社群憑證向後端換登入。
   *
   * 帳號已經存在 → 直接進去，跟以前一樣。
   * 後端說是新帳號 → 不建，改去確認畫面（ConsentScreen）：先同意條款、確認成年。
   * 憑證留在 pendingSocial，使用者確認完再帶著它送一次。
   *
   * 以前這裡是按一下就建好帳號，條款與年齡限制只有 Email 註冊那條路才有。
   */
  async function exchangeSocialCredential(provider: SocialProvider, credential: string) {
    const pending: PendingSocial = { provider, credential }
    try {
      onAuthenticated(await sendSocialCredential(pending), rememberMe)
    } catch (error) {
      const message = pendingDeletionMessage(error)
      if (message) {
        setRestorePrompt({
          message,
          restore: async () => onAuthenticated(await sendSocialCredential(pending, undefined, true), rememberMe),
        })
        return
      }
      if (!isConsentRequired(error)) throw error
      setPendingSocial(pending)
      setOptionsOpen(false)
      setMode('socialConsent')
    }
  }

  // 在確認畫面按返回：這次不建帳號。憑證丟掉，下次要重新走一次 Google／Facebook。
  function cancelSocialConsent() {
    setPendingSocial(null)
    resetStatus()
    setMode('welcome')
  }

  // 從歡迎頁的三選項進入 Email 帳密登入畫面
  function openEmailLogin() {
    resetStatus()
    setOptionsOpen(false)
    setMode('login')
  }

  async function submitRegister() {
    await runAuthAction(async () => {
      if (!agreed) {
        throw new Error('請先閱讀並同意服務條款與隱私權政策')
      }

      // 每一項都先在前端擋下來，並把錯誤標在對應欄位上。
      // 否則使用者只會在表單底部看到一句不知道該改哪裡的訊息——
      // 而那正是「改了半天還是過不去」的來源。
      const nameError = nicknameRuleError(registerName)
      if (nameError) {
        setRegisterNameError(nameError)
        throw new Error(nameError)
      }
      if (!isValidEmail(registerEmail)) {
        setRegisterEmailError('請輸入有效的 Email 格式')
        throw new Error('請輸入有效的 Email 格式')
      }
      if (!birthday) {
        throw new Error('請選擇出生年月日')
      }
      if (!isAdultBirthday(birthday)) {
        throw new Error('未滿 18 歲暫時不能使用同頻 Today')
      }

      const ruleError = passwordRuleError(password)
      if (ruleError) {
        setPasswordError(ruleError)
        throw new Error(ruleError)
      }
      if (password !== confirmPassword) {
        setConfirmPasswordError('密碼不一致，請重新確認')
        throw new Error('密碼不一致，請重新確認')
      }

      const result = await registerAccount({
        nickname: registerName,
        email: registerEmail,
        password,
        confirmPassword,
        // 舊的後端只認得年次那一欄，所以兩個都送（見 api.ts）
        birthYear: birthday.slice(0, 4),
        birthday,
        gender,
        termsAccepted: agreed,
      })
      setAuthMessage(`驗證碼已寄到 ${result.data.email}，${result.data.expiresInMinutes} 分鐘內有效`)
      setRegisterStep('verify')
    })
  }

  async function submitRegistrationCode() {
    await runAuthAction(async () => {
      const user = await confirmRegistration({ email: registerEmail, code: registerCode }, true)
      onAuthenticated(user, true)
    })
  }

  async function submitResetRequest() {
    await runAuthAction(async () => {
      if (!isValidEmail(email)) {
        setLoginEmailError('請輸入有效的 Email 格式')
        throw new Error('請輸入有效的 Email 格式')
      }
      const result = await requestPasswordReset(email)
      setAuthMessage(`驗證碼已寄到 ${result.data.email}，${result.data.expiresInMinutes} 分鐘內有效`)
      setForgotStep('verify')
    })
  }

  async function submitVerifyCode() {
    await runAuthAction(async () => {
      await verifyPasswordReset({ email, code: resetCode })
      setAuthMessage('驗證成功，請設定新密碼')
      setForgotStep('reset')
    })
  }

  async function submitResetPassword() {
    await runAuthAction(async () => {
      // 與註冊頁同一套檢查：這裡同樣是在「設定密碼」，少了它就會重現
      // 「按了沒反應、底部跳一句看不懂的話」那個狀況。
      const ruleError = passwordRuleError(newPassword)
      if (ruleError) {
        setNewPasswordError(ruleError)
        throw new Error(ruleError)
      }
      if (newPassword !== confirmPassword) {
        setConfirmPasswordError('密碼不一致，請重新確認')
        throw new Error('密碼不一致，請重新確認')
      }
      const user = await confirmPasswordReset({
        email,
        code: resetCode,
        newPassword,
        confirmPassword,
      })
      onAuthenticated(user, true)
    })
  }

  // 復原確認框：歡迎頁（社群登入）與 Email 登入頁都可能跳
  const restoreDialog = restorePrompt && (
    <div className="cr-confirm-mask" onClick={() => !submitting && setRestorePrompt(null)}>
      <div className="cr-confirm" role="alertdialog" aria-labelledby="restore-title" onClick={(e) => e.stopPropagation()}>
        <div className="cr-confirm-title" id="restore-title">要復原帳號嗎</div>
        <div className="cr-confirm-desc">{restorePrompt.message}<br />復原後刪除申請會取消，一切照舊</div>
        <div className="cr-confirm-actions">
          <button className="cr-confirm-cancel" type="button" disabled={submitting} onClick={() => setRestorePrompt(null)}>
            先不要
          </button>
          <button
            className="cr-confirm-ok"
            type="button"
            disabled={submitting}
            onClick={() => {
              const prompt = restorePrompt
              void runAuthAction(async () => {
                await prompt.restore()
                setRestorePrompt(null)
              })
            }}
          >
            {submitting ? '復原中' : '復原並登入'}
          </button>
        </div>
      </div>
    </div>
  )

  if (mode === 'welcome') {
    return (
      <AuthFrame variant="warm" center>
        {/* 以前整個畫面是一顆隱形的大按鈕（「輕觸畫面，開始同頻」）。看起來沒有按鈕，
            第一次來的人不知道要點哪裡；而且「開始」和「我已經有帳號」是兩件事，
            擠在同一下裡分不出來。現在是兩顆看得見的按鈕，開的是同一張選單。 */}
        <div className="welcome-v2">
          <BrandLockup />
          <SyncHero merged={heroMerged} peek={heroPeek} />
          <h1 className="login-main-title welcome-title">今天，<br />也找個懂你的人</h1>
          <p className="login-subtitle welcome-sub">從日常共鳴開始，慢慢認識彼此</p>
          <button className="keycap-btn" type="button" onClick={startWelcome}>
            開始
            <span className="keycap-arrow" aria-hidden="true" />
          </button>
          <button className="welcome-have" type="button" onClick={startWelcome}>
            已經有帳號？<u>登入</u>
          </button>
          {/* 測試期間顯示版本：回報問題時能直接對上是哪一版，不必先登入進設定頁 */}
          <span className="welcome-version">{APP_VERSION_LABEL}</span>
        </div>

        {/* 登入方式 Bottom Sheet */}
        <div
          className={`auth-options-mask${optionsOpen ? ' open' : ''}`}
          onClick={closeOptions}
        />
        <div
          className={`auth-options-sheet${optionsOpen ? ' open' : ''}`}
          role="dialog"
          aria-label="選擇登入方式"
          onMouseEnter={() => previewHero(true)}
          onMouseLeave={() => previewHero(false)}
          onFocus={() => previewHero(true)}
          onBlur={(e) => { if (!e.currentTarget.contains(e.relatedTarget as Node | null)) previewHero(false) }}
        >
          <div className="auth-options-handle" />
          <p className="auth-options-title">加入同頻 Today</p>

          {/* 主色只給一顆。以前三顆各一個顏色（白、藍、珊瑚漸層），最小的那行字
              才是「建立帳號」——第一次來的人最需要的入口反而最不顯眼。 */}
          <button
            className="keycap-btn"
            type="button"
            onClick={() => mergeThen(() => { resetStatus(); closeOptions(); setMode('register') })}
          >
            <Mail size={20} strokeWidth={2} aria-hidden="true" />
            用 Email 建立帳號
          </button>

          <div className="auth-options-or">或</div>

          <button className="keycap-btn is-plain" type="button" onClick={() => mergeThen(() => handleSocialLogin('google'), false)}>
            <span className="social-icon" aria-hidden="true"><GoogleIcon /></span>
            使用 Google 繼續
          </button>
          <button className="keycap-btn is-plain" type="button" onClick={() => mergeThen(() => handleSocialLogin('facebook'), false)}>
            <span className="social-icon" aria-hidden="true"><FacebookIcon /></span>
            使用 Facebook 繼續
          </button>

          <AuthNotice message={authMessage} error={authError} />

          <div className="auth-options-foot">
            <button type="button" onClick={() => mergeThen(openEmailLogin)}>
              已經有帳號？<u>用 Email 登入</u>
            </button>
          </div>
        </div>
        {restoreDialog}
      </AuthFrame>
    )
  }

  if (mode === 'forgot') {
    return (
      <AuthFrame variant="warm" onBack={() => { resetStatus(); setMode('login') }}>
        <section className="auth-title-block">
          <h1>忘記密碼</h1>
          <p>{getForgotDescription(forgotStep)}</p>
        </section>

        <div className="forgot-steps" aria-label="忘記密碼流程">
          <span className={forgotStep === 'account' ? 'active' : 'done'}>1</span>
          <span className={`step-connector ${forgotStep !== 'account' ? 'done' : ''}`} />
          <span className={forgotStep === 'verify' ? 'active' : forgotStep === 'reset' ? 'done' : ''}>2</span>
          <span className={`step-connector ${forgotStep === 'reset' ? 'done' : ''}`} />
          <span className={forgotStep === 'reset' ? 'active' : ''}>3</span>
        </div>

        <form className="auth-card forgot-card" onSubmit={(event) => event.preventDefault()}>
          {forgotStep === 'account' && (
            <>
              <AuthField
              icon="mail"
              value={email}
              onChange={handleEmailChange}
              placeholder="Email"
              inputMode="email"
              autoComplete="email"
              error={loginEmailError}
              onBlur={() => { if (email && !isValidEmail(email)) setLoginEmailError('請輸入有效的 Email 格式') }}
            />
              <button className="primary-login-button" type="button" disabled={submitting || !email.trim()} onClick={submitResetRequest}>
                {submitting && <span className="btn-spinner" aria-hidden="true" />}發送驗證碼
              </button>
            </>
          )}

          {forgotStep === 'verify' && (
            <>
              <AuthField icon="code" value={resetCode} onChange={setResetCode} placeholder="6 位數驗證碼" inputMode="numeric" autoComplete="one-time-code" />
              <div className="forgot-action-row">
                <button className="resend-button" type="button" disabled={submitting} onClick={submitResetRequest}>
                  重新發送
                </button>
                <button className="primary-login-button compact-button" type="button" disabled={submitting || resetCode.length < 6} onClick={submitVerifyCode}>
                  {submitting && <span className="btn-spinner" aria-hidden="true" />}下一步
                </button>
              </div>
            </>
          )}

          {forgotStep === 'reset' && (
            <>
              {/* 這一步同樣要符合密碼規則，所以用同一組提示；外層 div 只是給小窗定位用 */}
              <div className="password-hint-anchor">
                <AuthField
                  icon="lock"
                  value={newPassword}
                  onChange={handleNewPasswordChange}
                  placeholder="新密碼"
                  type={showNewPassword ? 'text' : 'password'}
                  autoComplete="new-password"
                  error={newPasswordError}
                  onFocus={resetPasswordHint.show}
                  onBlur={() => {
                    resetPasswordHint.hide()
                    setNewPasswordError(newPassword ? passwordRuleError(newPassword) : '')
                  }}
                  isPasswordToggle
                  isPasswordVisible={showNewPassword}
                  onAction={() => setShowNewPassword(!showNewPassword)}
                />
                <PasswordHint state={resetPasswordHint.state} rules={passwordRuleStates(newPassword)} />
              </div>
              <AuthField
                icon="lock"
                value={confirmPassword}
                onChange={handleResetConfirmChange}
                placeholder="確認新密碼"
                type={showNewPassword ? 'text' : 'password'}
                autoComplete="new-password"
                error={confirmPasswordError}
                onBlur={() => syncPasswordMatch(newPassword, confirmPassword)}
                isPasswordToggle
                isPasswordVisible={showNewPassword}
                onAction={() => setShowNewPassword(!showNewPassword)}
              />
              <button className="primary-login-button" type="button" disabled={submitting} onClick={submitResetPassword}>
                {submitting && <span className="btn-spinner" aria-hidden="true" />}重設密碼
              </button>
            </>
          )}
        </form>

        <AuthNotice message={authMessage} error={authError} />

        <p className="auth-switch">
          想起密碼了？
          <button type="button" onClick={() => { resetStatus(); setMode('login') }}>
            返回登入
          </button>
        </p>
      </AuthFrame>
    )
  }

  // 第一次用 Google／Facebook 登入：帳號還沒建，先確認條款與年齡。
  // 門檻跟 Email 註冊一樣，只是不用再填暱稱、Email、密碼——那些社群帳號已經給了。
  if (mode === 'socialConsent' && pendingSocial) {
    const pending = pendingSocial
    return (
      <ConsentScreen
        heading="再確認兩件事"
        description={`第一次用 ${PROVIDER_NAME[pending.provider]} 登入，建立帳號前需要你確認`}
        onSubmit={async (answer) => {
          onAuthenticated(await sendSocialCredential(pending, answer), rememberMe)
        }}
        onBack={cancelSocialConsent}
        exitPrompt="先不建立帳號？"
        exitLabel="返回"
        onExit={cancelSocialConsent}
      />
    )
  }

  if (mode === 'register') {
    return (
      <AuthFrame variant="clean" onBack={() => { resetStatus(); setMode('login') }}>
        <section className="register-heading">
          <h1>建立帳號</h1>
          <p>填好下面幾項就能開始</p>
        </section>

        {registerStep === 'form' ? (
          <form
            className="register-form"
            onSubmit={(event) => {
              event.preventDefault()
              submitRegister()
            }}
          >
            <FloatingField label="暱稱">
              <AuthField
                icon="user"
                value={registerName}
                onChange={handleRegisterNameChange}
                placeholder="想被怎麼稱呼"
                autoComplete="nickname"
                suffix={`${registerName.length}/20`}
                error={registerNameError}
                onBlur={() => setRegisterNameError(registerName ? nicknameRuleError(registerName) : '')}
              />
            </FloatingField>
            <FloatingField label="電子郵件">
              <AuthField
                icon="mail"
                value={registerEmail}
                onChange={handleRegisterEmailChange}
                placeholder="you@example.com"
                inputMode="email"
                autoComplete="email"
                error={registerEmailError}
                onBlur={() => { if (registerEmail && !isValidEmail(registerEmail)) setRegisterEmailError('請輸入有效的 Email 格式') }}
              />
            </FloatingField>
            <FloatingField label="密碼">
              <AuthField
                icon="lock"
                value={password}
                onChange={handlePasswordChange}
                placeholder="設一組密碼"
                type={showRegisterPassword ? 'text' : 'password'}
                autoComplete="new-password"
                error={passwordError}
                onFocus={registerPasswordHint.show}
                onBlur={() => {
                  registerPasswordHint.hide()
                  setPasswordError(password ? passwordRuleError(password) : '')
                }}
                isPasswordToggle
                isPasswordVisible={showRegisterPassword}
                onAction={() => setShowRegisterPassword(!showRegisterPassword)}
              />
              <PasswordHint state={registerPasswordHint.state} rules={passwordRuleStates(password)} />
              {/* 規則寫在欄位下面、一直看得到。以前塞在提示字裡，字太長被右邊的眼睛圖示切掉 */}
              <span className="field-help">8 碼以上，要有英文和數字</span>
            </FloatingField>
            <PasswordStrength password={password} />
            <FloatingField label="確認密碼">
              <AuthField
                icon="lock"
                value={confirmPassword}
                onChange={handleConfirmPasswordChange}
                placeholder="再輸入一次"
                type={showRegisterPassword ? 'text' : 'password'}
                autoComplete="new-password"
                error={confirmPasswordError}
                onBlur={() => syncPasswordMatch(password, confirmPassword)}
                isPasswordToggle
                isPasswordVisible={showRegisterPassword}
                onAction={() => setShowRegisterPassword(!showRegisterPassword)}
              />
            </FloatingField>
            <FloatingField label="出生年月日">
              <BirthdayField value={birthday} onChange={(value) => { clearAuthError(); setBirthday(value) }} />
            </FloatingField>

            <div className="gender-field">
              <span>性別（選填）</span>
              <div className="gender-options">
                <button type="button" className={gender === 'MALE' ? 'selected' : ''} onClick={() => setGender('MALE')}>
                  <span className="gender-icon" aria-hidden="true"></span>
                  男生
                </button>
                <button type="button" className={gender === 'FEMALE' ? 'selected' : ''} onClick={() => setGender('FEMALE')}>
                  <span className="gender-icon" aria-hidden="true"></span>
                  女生
                </button>
                <button type="button" className={gender === 'PRIVATE' ? 'selected' : ''} onClick={() => setGender('PRIVATE')}>
                  <span className="gender-icon" aria-hidden="true"></span>
                  不想透露
                </button>
              </div>
            </div>

            <TermsRow agreed={agreed} onChange={(next) => { clearAuthError(); setAgreed(next) }} onOpen={setLegalDoc} />

            <AuthNotice message={authMessage} error={authError} />

            <button className="register-submit" type="submit" disabled={submitting || registerName.trim().length === 0}>
              {submitting && <span className="btn-spinner" aria-hidden="true" />}{submitting ? '寄送中' : registerName.trim().length === 0 ? '先填暱稱' : '建立帳號'}
            </button>
          </form>
        ) : (
          <form
            className="register-form"
            onSubmit={(event) => {
              event.preventDefault()
              submitRegistrationCode()
            }}
          >
            <p className="register-verify-copy">驗證碼已寄到 {registerEmail}。請輸入 6 位數驗證碼完成建立帳號</p>
            <FloatingField label="驗證碼">
              <AuthField icon="code" value={registerCode} onChange={setRegisterCode} placeholder="6 位數驗證碼" inputMode="numeric" autoComplete="one-time-code" />
            </FloatingField>
            <div className="forgot-action-row">
              <button className="resend-button" type="button" disabled={submitting} onClick={submitRegister}>
                重新發送
              </button>
              <button className="primary-login-button compact-button" type="submit" disabled={submitting || registerCode.length < 6}>
                {submitting && <span className="btn-spinner" aria-hidden="true" />}完成註冊
              </button>
            </div>
            <button className="text-link-button" type="button" onClick={() => { resetStatus(); setRegisterStep('form') }}>
              返回修改資料
            </button>
            <AuthNotice message={authMessage} error={authError} />
          </form>
        )}

        <p className="auth-switch">
          已經有帳號了？
          <button type="button" onClick={() => { resetStatus(); setMode('login') }}>
            立即登入
          </button>
        </p>
        {legalDoc && <LegalModal type={legalDoc} onClose={() => setLegalDoc(null)} />}
      </AuthFrame>
    )
  }

  return (
    <AuthFrame variant="warm" onBack={() => { resetStatus(); setMode('welcome') }}>
      <section className="auth-title-block">
        <h1>歡迎回來</h1>
        <p>用 Email 登入</p>
      </section>

      <form className="login-form" onSubmit={(event) => { event.preventDefault(); submitLogin() }}>
        <FloatingField label="Email">
          <AuthField
            icon="mail"
            value={email}
            onChange={handleEmailChange}
            placeholder="you@example.com"
            inputMode="email"
            autoComplete="email"
            error={loginEmailError}
            onBlur={() => { if (email && !isValidEmail(email)) setLoginEmailError('請輸入有效的 Email 格式') }}
          />
        </FloatingField>
        <FloatingField label="密碼">
          <AuthField
            icon="lock"
            value={password}
            onChange={setPassword}
            placeholder="你的密碼"
            type={showPassword ? 'text' : 'password'}
            autoComplete="current-password"
            isPasswordToggle
            isPasswordVisible={showPassword}
            onAction={() => setShowPassword(!showPassword)}
          />
        </FloatingField>
        <div className="login-options">
          <label className="remember-row">
            <input type="checkbox" checked={rememberMe} onChange={(e) => setRememberMe(e.target.checked)} />
            記住我
          </label>
          <button className="forgot-button" type="button" onClick={openForgot}>
            忘記密碼
          </button>
        </div>
        <AuthNotice message={authMessage} error={authError} />
        {/* 還不能按的時候，字直接寫出還缺什麼 */}
        <button className="primary-login-button" type="submit" disabled={submitting || email.trim().length === 0 || password.length === 0}>
          {submitting && <span className="btn-spinner" aria-hidden="true" />}
          {submitting ? '登入中' : email.trim().length === 0 || password.length === 0 ? '先填 Email 和密碼' : '登入'}
        </button>
      </form>

      <p className="auth-switch">
        還沒有帳號？
        <button type="button" onClick={() => { resetStatus(); setMode('register') }}>
          建立帳號
        </button>
      </p>
      {restoreDialog}
    </AuthFrame>
  )
}
