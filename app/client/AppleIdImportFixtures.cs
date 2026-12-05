// SPDX-License-Identifier: GPL-2.0-only
namespace NekoDrop;

// Test-only, not secret. The same throwaway 2048-bit RSA key in five formats:
// OpenSSL 4.1.0 genrsa -traditional, rsa -traditional -des3 / -aes256,
// and pkcs8 -topk8 -v2 aes-256-cbc / -nocrypt.
internal static class AppleIdImportFixtures
{
    internal const string Passphrase = "nekodrop-test";

    internal const string Traditional3Des = """
        -----BEGIN RSA PRIVATE KEY-----
        Proc-Type: 4,ENCRYPTED
        DEK-Info: DES-EDE3-CBC,B241A00FE99DE233

        ADx3dDheXe8NHma8ShLFFH5ng6jjLVpe6ofuEfG6Qmdx0vgEU7rkj+5/oKV/TuZ/
        g1/4FxL1o+wcei+iCXOHlz29bfl0GnlMMu+GDfFPHepSivjo8azCm5naam5ABfCA
        8H6zbKz+mgKSUqEdJIumVNctKJJji54CzCeV71HUjbQjrtNo+XIBY7UbTlBTkvk0
        naml1wEOux/Aqk148hTKSZlOXj3vZejoiv2bEk2TdSTyx29Uk7i91PtRf1GEVRQy
        fqaCwqrwsE4Nb8vO9XykNVuvaItpjOsTO1IUiZJSoX0MJvSQde/LmHRM59Er8Gaz
        j/N0D57Rr9aHieudiYvMWtLzQ+I/Z4Lglwut7kcOmuKEV4JNb447FLAB9gjQZ4vl
        QPz3BxDeCHJTX8jiH8uTeiusYrAIzUFtoiDSm5/oqCzji1HoLT27/n3gk3w+Ah53
        evuQ5zyvnXpTxwrck4wnByQOFWv1CRvV0Zof9+rIqe4zP8a1CVNQOqHCxHUXsKn6
        f4x+rivVzywCRfM3OlYb/P3K3U0gYS8JXQQzP0hAr0dsceodeguIhZlCIt+F4vfD
        T1GzDm3qRm8E3zZsakqlW+1A36FknxzxKXk+DfXQ0F7RhA4Y/ghd8A8yx9L1yWDq
        N2lIW5N0nLHt+pnMCvUPUUyq2E4w7oJZVO4zgzsdl1/nGg+bZjyeC4w/Cl981Gfd
        18mhcCdTdffIJvecNJP0HfzYcOTz8RMeT7lt61p55wm5crqVyqQbX83CJ78RIyNz
        pfjo1IrkYmqKVBTT5r5W1nK4Mtb+JRz2sya+GPq1i5wBY0+ZlHHf6dLey+X6n7zg
        Slf4Sjz4fW3CwZ8lUQJXh7ZwyvlQVT4so4MXJT4ji+FPnun61xInBxg2MCuG7/i6
        1t0Y2w6tv99/uDqElNc5mcsMXbQYSN9EZodqv7qcD7mdw7x9eyd8salRtDAYZi8h
        dueJgnph6lfi6AtrYJYWDefVELwtI+FXmWXFKHpKpADkUq7ZsNSP+djO0k/tKoLn
        JowFmgjXVcMYBQdVA69Y8198ErEFSy/hpJxOr3+/gvKW/ZmlJs8wsP70UB0XOhEg
        kHxwe2LCgKMsn5oQdavQd1mBHThBm0ywmuUk+lTWUYJUtyiQD/KTGhzVsHqxw5qJ
        xpCFjdsUp/wNAcAl6evSuUQijEBJXb/6X4lTnfQUNsjXBdrzMLhVCm1fm/T3MP7a
        8PEzlN8OADvtFNLqYdMSY0CYK0qab4cebWWUqnob0CD3zWDSuz2D/jJMzx3UB3j8
        UlfFIJR2K+B0tHLBGupOKheXTWiI7PUW0iOn5DoNAqCNTcnYlOgkPOyER1NwqMzf
        zGBLqIMT6ozKrzuPE9pCTkamR3qMAgTlNBs8dz++mMgpmZtQb7nQeV7qucw9eUdf
        I1VKtCaCY6rTMkwyqBpgAXY6Ha0IMtfnpwDmLtpy9l/UKqHa7sFSXv4RVXfrRBBx
        TIRtBNhUuYkmhr7rd1ACO5Lqj3kkQtw56RQq5SWtKU18w8MsCtfat6KA/8CGjb7E
        HtZDi0Q4Xerq5WJNIol+slbrBuLdO3kbx97WMgOLKTIO4D3i4wnXsg==
        -----END RSA PRIVATE KEY-----
        """;

    internal const string TraditionalAes256 = """
        -----BEGIN RSA PRIVATE KEY-----
        Proc-Type: 4,ENCRYPTED
        DEK-Info: AES-256-CBC,A895D35C7E0B7961364FBF43687B2D18

        ZA3iCqIKf4cQTBI1POI3CwiiG2wc/blNFoF/W9iS+XpTRnejQSLgKrJMrKXoCzd5
        cQ+AqXiXJedm8IsArr8jLAHAoB0y/NfWGojj+y/AwUbWa882LFxVb3r0qzrnyf8R
        s+Dc6+P43Ul2pYq6+HfyQMHtLPEVSlHEIQ4O+YH1kkN0ejfF5venPfGF+DATxH7o
        P5uAZQbmj1cNFEdHiyKwsNjoLnhjc429ajhkp4x7oMWvkmut1QcNbGDfFPOyKY6O
        V2J0jDtjILpE3yC25qMJNPFCxz2sbPoB2a9mX4bGRutGNXIKFHxLNASLzcozxr/i
        MWkQZRh95X9tb3iqB96N0mh7zuhHE60wUNBgVmDSOfXxTMu1a1wVecgAJJrY9oMo
        b67sNz469GiAkTzoT72NYKnGiiR9qKXCLiCStKvf1LfGmq8acH/SbSOASL5IKs2t
        Twkw4oxW+xq9f3JUdzvr5jUjtN5sdmHFmj87L73EVylBKadYCySL6YyGj5nqUx/u
        nAc6DjgkmLonWo+ksjFyV/5JB40LeYGBPTVzJPyQbrk9f5lE/7p51Wp04C7sqsWC
        7e52gJ6NWMBfMiNG7FNlTmk5NsP2gVXgnLNLw0OHOIaixZRj/vo86z7UtXyY4Fn2
        D5RHoPhp+PSkeg/2gOsnfS9oAC4h/tg6+RmtPUrkSICu+y+oAeWDe7tmSDP4w/8j
        LWalGgprnqFfs68DeEfv/CA0BRuz+JGi+AAVSHbzUMz77xS6JKXFNklH9OkjD9tS
        2XSlQmnRXyeeI3uXSgS7ugxxFh2ayAeoU3bniyBBBD9Xz7LAn7qsLk5mIqZq3uCS
        DQIaD6dik7QaXKJX8I1W3CBTDiC+VX7ks+LbrKUtCgij5kCB76dOcY+hTWBKMoVX
        uLvw7kQCBznuAI3FiC65LEd3Y88wxt6L78bkiFCzVXDf8N5XzZf7bm+ftMRjkR/l
        wI92i7hvHtdyhLSiPVeR2SiFbN6MqP4VU1y5J9nnEMgpsMswHQZJKlnY7HPpYLyr
        QM0hUxWejBNBeuMlfRztf9sRnW9K8mP59PRx09SnZnwZ5hyKd16TOC1suXP0Hbho
        zqUL+0sLHpLvBvlXH7+uiRxdq6p2mfQJwEn71fJxdYXLKpIvjcUmPhOp52eZPP13
        Tq8eO5w4KsiqoiWH/hQF8ZNvXqauGLYsEnCrE9vFV26FOy7XqQKQ0K/C6ckkBmlU
        k9ntR7OR/ej1cO1tOg2P6jSwwpBduFPc0nkJDPmipf+7H53y2dXwxS20Iu0GkEra
        f5Ov3btzdvij44/YOWNqvmoZX9ECgAUkyOQ3uLo0KXt5vy7TYJu6v1XnxRWHB9Kl
        iJmz4pcr+xPT6I+OJWrtD2kC4wapB0Q36+GaFmY1HZOvBLT6c8T+pVPFEdUOo3aw
        DzR8Daam1C3IQZxKNq0lzIENwS3sJZEcU04D2uVz5X41wbT37Z2EpiZHgDwfEWsm
        IvhXtAMZ76uOuU5UaxV+HRDPewjSJfxzf2BNEhwwDf0CMSTQ6iOTCjUCEtFOZYoS
        ZOTJQWTbaAtVmseSgl1jbNQVoh/IJXJ1QWFUwUDZVFtCzOI9KwhFwiO47b9v0HKg
        -----END RSA PRIVATE KEY-----
        """;

    internal const string EncryptedPkcs8 = """
        -----BEGIN ENCRYPTED PRIVATE KEY-----
        MIIFNTBfBgkqhkiG9w0BBQ0wUjAxBgkqhkiG9w0BBQwwJAQQvDM2rqU7YYAmK15q
        HLdaSQICCAAwDAYIKoZIhvcNAgkFADAdBglghkgBZQMEASoEEC25iz48YVTZmjaR
        cv4r5m8EggTQn6xswpCpHJqVG+CW+NXctQ15YjVUh69NOc0lvHVdFNrr8Jwbkmci
        C0NW9eYOc3NhG6SQsHEv9Td8bJHL0t/9FTHr7GkyDr4HDALLSe/Cp0kSxcM9eWZb
        0wc78d6ZnbGMRw6frnGxYeYeJfdiPIddzcpmdTF+PyukSW4X2+TzBIZZIotZzwws
        MA3x6MTdfhLnFaOFuDY/uoNHMXYG9IIs/o+690cjYxp/rIw/tE2oRkYeUVo++7/r
        Rd3jQiqzsGLZe4o2GbYrruzylIr/wXoxcaxxbqQ4A5jFPkboGm3Tyi0G4WX8LB/Z
        f1FZ4E0lIWkWJXzvjmGFcNrrz6usFOd/9KQpkaOTOSL73LkdjYzKiEKlg1K7JPM6
        3LI9m6ryT+Cq4Ozx9i9uN18CwYhRL2hpeyHMRdZ3+HUe3pbdmTkZ59gE7Sv6iZTK
        v7RFwZeYa4RUd1b9g/zVfozw0aHrQZjbtqNmVa3zSll+V2VDUfSRMF6hPawKzquH
        hQDesSwsK++W3w2s14u/b/UYJUcGKHPOSSf6g+/Tq0OCFL7bCPMFeQb0T4GXiYKL
        JlR6oKgvsALS7zNs1YhNgXf7jbNpM2jXU8JgAc9f0jWbpmSjUOdM8D/k/AJ6QqaU
        QH63WXEdeCNETjGje8s09x6kq3XalvKtXXS4imhmM56ehdQQQWyJT8MT1F6PaOpd
        kVu6gNtzUBLXHOUlZMnPaic0cVkY/zDxelsOhhkC1nXx7oTemru3fi7ndzsHxLFx
        GUL1qW3j4NmmET16OrmehYG1pkCelgvinQ6OJGoZOwVuvAQ3+bcu4FmlOaZ7MiG8
        ad8YP9CpxIgxejC8J8+8Mmsvixi6tU0PJ3VvYykAIq5Zv0/OvZ5D1uBGyuT4uZPl
        5O3R7reLaulH4DQrTIVSpKtVXW/iFn5B2aLJFsnbZGk/zaWeUCDcDgvukoozXjXZ
        GJHSehXR5pbNM3R9aNYaaock4FtcUfu68T76CF1BY+zB4jAn86efODDWOXSLxy8t
        1JR3K40zOOVxDHdakPHcfMGb2MM3zZnXZrfQDlVuiarqTSwNC0uVvw1bm9hb57zO
        olGtdpz14QlE5zDBAIBUyd8SFa+zzgLLdRTeb2pbjlqmNEmGxOmdzPxVylcOFgIn
        su+1QFCG3vwhXCK1Ru+a7+k7030OBTG+iWUa05rcLNGxiG4rnuig/DrVHd9Y2nf2
        3JY2Jdr91xubeFYeazBI69oYKgQYpq2iNZb/15f9suoC5oExxmt5NlTj1hP6pDF+
        EzO9TAB6KQuobckHAHlQhUkkOL77zAANiwWUGVMutqDWhLA68kmj/LEtAMRZTlpT
        mk8w5SiIvm+IAHAKrM9HAmZli35PF2C6YHRCreXo2dqKc5NTGixG5H7n707lfEnX
        IifJQ0BfWPYAOGoXt6hZR40z9HgF1kZC1IBE1UM4dSiovJ+nR2zF5ERkHumiqFBf
        aQiVlmVmj5qQ4B7kP/mxA6E0SLdg5eqY/hkBR4IEaKw/dpNLKmlFHuKXNv2C8rnP
        /W4Tv3+LcoIzKlUFBsM5xhYlN7qjXAHbnd71+LSpC2f6yCBvU8IZXp1gGA8NMydP
        ndk8+bGPQHtnxFwYpjFznO75doOPzqII1QWEq2jps6nURMueGVRx1ps=
        -----END ENCRYPTED PRIVATE KEY-----
        """;

    internal const string Pkcs1 = """
        -----BEGIN RSA PRIVATE KEY-----
        MIIEowIBAAKCAQEA0UiRgXGyZ19d5bUrFpJSivtTeNWBkd2KJhV7+JDYvbd2B7Wx
        uJ1iMlaaOttuwHbeFnH0wbLZvMvwV2HU19FHdvbRZ/DgWA5i2H26ApvgXpipl5+B
        dlOAfH0GgZ76kd8SsZPKAxZDeDbYqio49yNmddxlDWuGJ5Jhmodf79lC9kl5GwH0
        0il7h0KBohDDdeff+u2VUUWvtBjO/zwGOf6/d6EXjoNa5N3ldf8fAHE32p8ptbpn
        mN8o49785WyHaZBQqD2Ll+Yws8cEctB6qz6GWYnMJ76JIyYdwBV5KFPBwecsl/W/
        5kvv57yaAtYBJR0LQJwgIb3plgjmgNb4wPw/2wIDAQABAoIBAAKsqDtcvhhnFhaY
        5ZeQwCBJjOwG4nSAPcM11BM9mp92CDqZ/k7rJ/WXuLnW0wf/nN/xjdyp0fGBM62S
        MPufD4g8KDnpUJyfdnDozmc5IbljvwsSfT+LWqF8oYgnhXE2xhDh4BuA/dS78rHd
        /0NdPvJzohD1Vk4MJ1Yns7incJ0gFk3a2VHyw1sFF6JeVtxbX6HN4o0QYCIDloXX
        HhQ9I8fEFlneNiKWJhkH8V73cVdXSfk+/wpa/c4P6t5DYq978pBuLSKkPLaPHjQr
        9ErlFoQOpCY1yOGsQKDnHgTlrnJS/uw5vFjUv5JdplNal33FlmF4x0E8s4badf5c
        CDn2vsUCgYEA+5y7cOfcmEzmDmdxTDV/vrYyiVp7M2Qbx12N74xfF5CSfjtHVLqi
        mYE9483w5KEXMYp7giVsQlv/8VExezHsOIuR10+fNRb6HSm/+Nm/U3NKe45zZWmO
        NkPkDPBLi8GcCvkFEZV4clrl7pZcNq5PVmHwPO1p6zH6hny2OvBd9xUCgYEA1O7e
        YW+zWPpWv4GL/E/FhBlR8J89DWMtns7gZW69wjgZuF1NckgZxPJzKX7542o++HbB
        e7viHbAm5jtbAY8FvdLHCrCz/80l7ShPLkNlZZi2KHLMkEBahmMNh7mTVtvvqPc7
        Fvzj36LHevlDRpvEB/6QxCyMAPjsCKYgQbalFy8CgYBu8UfQ29tvqBCUb1YMlVZT
        YADegW/rVAvPl1e7NTjEqjF9yWOFX5nMd6kzZh3+oW0ZogcddqTKichLvlJEENoo
        gJn4xxnbDduQulT0RAbRo/dGjaQiJi3XjY3jipy07dSBHhX3D+IBAkV6MwBL+AXx
        f9Ou+bwHQY1GeXzcdhnolQKBgQCyT6oYDDMzIsg8LJ7uVlr/6Tgt+RtmN5R/dZyC
        NH9hwhr/wdpWBjzWKXX43OUj5NgAt2oFVOvgkp+wkyn9nyhessCNmjXR05icBfJw
        um2R65U3QBNABTQJb69n5iaVSS5j300zTekBYM4Nk+kbmttJGoteTDOdqNX31C4U
        +X88bwKBgC4toQ3QW8l5JZtGqFilmchq+HKYjDn/9qNE0ihXuVjbQJbF7JDaZlhz
        9XN21I618OHyFlQXEL9cPuV/7EILgNgkNXGJ5WAw5UQBhT2Er5zzSkQy9nWfLx0z
        HacsL6Zg1miW5tnqqDj0jUKRwL0c7hcsP7DzlXxbP8JuOHVMdvPF
        -----END RSA PRIVATE KEY-----
        """;

    internal const string Pkcs8 = """
        -----BEGIN PRIVATE KEY-----
        MIIEvQIBADANBgkqhkiG9w0BAQEFAASCBKcwggSjAgEAAoIBAQDRSJGBcbJnX13l
        tSsWklKK+1N41YGR3YomFXv4kNi9t3YHtbG4nWIyVpo6227Adt4WcfTBstm8y/BX
        YdTX0Ud29tFn8OBYDmLYfboCm+BemKmXn4F2U4B8fQaBnvqR3xKxk8oDFkN4Ntiq
        Kjj3I2Z13GUNa4YnkmGah1/v2UL2SXkbAfTSKXuHQoGiEMN159/67ZVRRa+0GM7/
        PAY5/r93oReOg1rk3eV1/x8AcTfanym1umeY3yjj3vzlbIdpkFCoPYuX5jCzxwRy
        0HqrPoZZicwnvokjJh3AFXkoU8HB5yyX9b/mS+/nvJoC1gElHQtAnCAhvemWCOaA
        1vjA/D/bAgMBAAECggEAAqyoO1y+GGcWFpjll5DAIEmM7AbidIA9wzXUEz2an3YI
        Opn+Tusn9Ze4udbTB/+c3/GN3KnR8YEzrZIw+58PiDwoOelQnJ92cOjOZzkhuWO/
        CxJ9P4taoXyhiCeFcTbGEOHgG4D91Lvysd3/Q10+8nOiEPVWTgwnViezuKdwnSAW
        TdrZUfLDWwUXol5W3Ftfoc3ijRBgIgOWhdceFD0jx8QWWd42IpYmGQfxXvdxV1dJ
        +T7/Clr9zg/q3kNir3vykG4tIqQ8to8eNCv0SuUWhA6kJjXI4axAoOceBOWuclL+
        7Dm8WNS/kl2mU1qXfcWWYXjHQTyzhtp1/lwIOfa+xQKBgQD7nLtw59yYTOYOZ3FM
        NX++tjKJWnszZBvHXY3vjF8XkJJ+O0dUuqKZgT3jzfDkoRcxinuCJWxCW//xUTF7
        Mew4i5HXT581FvodKb/42b9Tc0p7jnNlaY42Q+QM8EuLwZwK+QURlXhyWuXullw2
        rk9WYfA87WnrMfqGfLY68F33FQKBgQDU7t5hb7NY+la/gYv8T8WEGVHwnz0NYy2e
        zuBlbr3COBm4XU1ySBnE8nMpfvnjaj74dsF7u+IdsCbmO1sBjwW90scKsLP/zSXt
        KE8uQ2VlmLYocsyQQFqGYw2HuZNW2++o9zsW/OPfosd6+UNGm8QH/pDELIwA+OwI
        piBBtqUXLwKBgG7xR9Db22+oEJRvVgyVVlNgAN6Bb+tUC8+XV7s1OMSqMX3JY4Vf
        mcx3qTNmHf6hbRmiBx12pMqJyEu+UkQQ2iiAmfjHGdsN25C6VPREBtGj90aNpCIm
        LdeNjeOKnLTt1IEeFfcP4gECRXozAEv4BfF/0675vAdBjUZ5fNx2GeiVAoGBALJP
        qhgMMzMiyDwsnu5WWv/pOC35G2Y3lH91nII0f2HCGv/B2lYGPNYpdfjc5SPk2AC3
        agVU6+CSn7CTKf2fKF6ywI2aNdHTmJwF8nC6bZHrlTdAE0AFNAlvr2fmJpVJLmPf
        TTNN6QFgzg2T6Rua20kai15MM52o1ffULhT5fzxvAoGALi2hDdBbyXklm0aoWKWZ
        yGr4cpiMOf/2o0TSKFe5WNtAlsXskNpmWHP1c3bUjrXw4fIWVBcQv1w+5X/sQguA
        2CQ1cYnlYDDlRAGFPYSvnPNKRDL2dZ8vHTMdpywvpmDWaJbm2eqoOPSNQpHAvRzu
        Fyw/sPOVfFs/wm44dUx288U=
        -----END PRIVATE KEY-----
        """;
}
